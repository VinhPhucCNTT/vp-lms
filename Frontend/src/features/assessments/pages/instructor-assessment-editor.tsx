import { useCallback, useLayoutEffect, useRef, useState, useSyncExternalStore, type FormEvent } from "react";
import { Link, useParams, useSearchParams } from "react-router-dom";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { ApiError, getBaseUrl } from "@/lib/api-client";
import { getApiSession, subscribeApiSession } from "@/lib/api-session";
import { ErrorState, LoadingState } from "@/shared/components/api-states";
import {
  assessmentEditSchema, assessmentManagementApi, definiteAssessmentRejection, matchesAssessmentEdit,
  type AssessmentEdit, type ManagedAssessment,
} from "../assessment-management-api";
import {
  assessmentQuestionManagementApi, type QuestionChange, type QuestionSnapshot,
} from "../assessment-question-management-api";
import { AssessmentQuestionsPanel, type PendingQuestionChange } from "../components/assessment-questions-panel";
import {
  assessmentSettingsInput, assessmentValidationMessage, AssessmentSettingsFields, settingsDraft, type AssessmentDraft,
} from "../components/assessment-settings-fields";

const pendingEdits = new Map<string, AssessmentEdit | null>();
// A route instance can disappear while the request is still acquiring antiforgery or saving.
const assessmentWrites = new Map<string, Promise<unknown>>();
const pendingQuestions = new Map<string, { change: QuestionChange; sessionId: string }>();
const pendingMarkers = new Map<string, boolean>();

subscribeApiSession(() => {
  const sessionId = getApiSession()?.id;
  for (const [key, pending] of pendingQuestions) {
    if (pending.sessionId !== sessionId) pendingQuestions.delete(key);
  }
});

function readPending(key: string) {
  if (pendingEdits.has(key)) return pendingEdits.get(key) ?? null;
  try {
    const stored = sessionStorage.getItem(key);
    return stored === null ? null : assessmentEditSchema.parse(JSON.parse(stored));
  } catch {
    return null;
  }
}

function questionPending(key: string): PendingQuestionChange {
  const draft = pendingQuestions.get(key);
  if (draft && draft.sessionId === getApiSession()?.id) return draft.change;
  if (pendingMarkers.has(key)) return pendingMarkers.get(key) ? "payloadUnavailable" : null;
  try {
    return sessionStorage.getItem(key) === "1" ? "payloadUnavailable" : null;
  } catch {
    return null;
  }
}

function keepQuestionPending(key: string, change: QuestionChange | null, sessionId: string) {
  if (change) pendingQuestions.set(key, { change, sessionId });
  else pendingQuestions.delete(key);
  try {
    if (change) sessionStorage.setItem(key, "1");
    else sessionStorage.removeItem(key);
    pendingMarkers.delete(key);
  } catch {
    pendingMarkers.set(key, change !== null);
  }
}

const settingsLabels: Record<keyof AssessmentDraft, string> = {
  title: "Title", description: "Description", timeLimitMinutes: "Time limit", maxAttempts: "Maximum attempts",
  availableFrom: "Opening time", availableUntil: "Closing time", showResults: "Result visibility",
};
type SettingsConflict = { field: keyof AssessmentDraft; mine: string | boolean; saved: string | boolean };

function keepSettingsEdits(saved: AssessmentDraft, base: AssessmentDraft, intended: AssessmentDraft) {
  const draft = { ...saved };
  const conflicts: SettingsConflict[] = [];
  for (const field of Object.keys(settingsLabels) as (keyof AssessmentDraft)[]) {
    if (base[field] === intended[field]) continue;
    Object.assign(draft, { [field]: intended[field] });
    if (saved[field] !== base[field] && saved[field] !== intended[field]) {
      conflicts.push({ field, mine: intended[field], saved: saved[field] });
    }
  }
  return { draft, conflicts };
}

export function InstructorAssessmentEditor() {
  const { activityId } = useParams<{ activityId: string }>();
  const session = useSyncExternalStore(subscribeApiSession, getApiSession);
  const apiTarget = getBaseUrl();
  if (!activityId) return <p>Assessment details are unavailable.</p>;
  if (!session || session.user.role !== "instructor") return <p>Sign in again to open this assessment.</p>;
  return <AssessmentEditor key={JSON.stringify([apiTarget, session.user.id, activityId, session.id])}
    activityId={activityId} accountId={session.user.id} sessionId={session.id} apiTarget={apiTarget} />;
}

function AssessmentEditor({ activityId, accountId, sessionId, apiTarget }: {
  activityId: string; accountId: string; sessionId: string; apiTarget: string;
}) {
  const [context] = useSearchParams();
  const courseId = context.get("course");
  const moduleId = context.get("module");
  const scope = JSON.stringify([apiTarget, accountId, activityId]);
  const key = `vp-lms.assessment-settings:${scope}`;
  const questionKey = `vp-lms.assessment-question-pending:${scope}`;
  const [saved, setSaved] = useState<ManagedAssessment | null>(null);
  const [draft, setDraft] = useState<AssessmentDraft | null>(null);
  const currentSettings = useRef<{ saved: ManagedAssessment; draft: AssessmentDraft } | null>(null);
  const conflictsRef = useRef<SettingsConflict[]>([]);
  const [conflicts, setConflicts] = useState<SettingsConflict[]>([]);
  const [snapshot, setSnapshot] = useState<QuestionSnapshot | null>(null);
  const [questionChange, setQuestionChange] = useState(() => questionPending(questionKey));
  const [questionBusy, setQuestionBusy] = useState(false);
  const [questionError, setQuestionError] = useState("");
  const [questionNotice, setQuestionNotice] = useState("");
  const [pending, setPending] = useState(() => readPending(key));
  const [readState, setReadState] = useState<"loading" | "waiting" | "ready" | "failed" | "unavailable" | "expired">("loading");
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [stored, setStored] = useState(true);
  const mounted = useRef(false);
  const read = useRef<AbortController | null>(null);
  const sameSession = useCallback(() => getApiSession()?.id === sessionId && getBaseUrl() === apiTarget, [sessionId, apiTarget]);
  const active = useCallback(() => mounted.current && sameSession(), [sameSession]);
  const expired = useCallback((failure: unknown) => mounted.current && getApiSession() === null &&
    failure instanceof ApiError && failure.status === 401, []);
  const returnPath = courseId && moduleId && (!saved || saved.moduleId === moduleId)
    ? `/instructor/courses/${encodeURIComponent(courseId)}?${new URLSearchParams({ module: moduleId,
        modulePage: context.get("modulePage") ?? "1", activityPage: context.get("activityPage") ?? "1" })}`
    : "/instructor/courses";

  const remember = useCallback((edit: AssessmentEdit | null) => {
    setPending(edit);
    try {
      if (edit === null) sessionStorage.removeItem(key);
      else sessionStorage.setItem(key, JSON.stringify(edit));
      pendingEdits.delete(key);
      setStored(true);
    } catch {
      pendingEdits.set(key, edit);
      setStored(false);
    }
  }, [key]);

  const installSettings = useCallback((assessment: ManagedAssessment, nextDraft: AssessmentDraft, overlaps: SettingsConflict[]) => {
    currentSettings.current = { saved: assessment, draft: nextDraft };
    conflictsRef.current = overlaps;
    setSaved(assessment);
    setDraft(nextDraft);
    setConflicts(overlaps);
  }, []);

  function updateSettings(nextDraft: AssessmentDraft) {
    const current = currentSettings.current;
    if (current) installSettings(current.saved, nextDraft, conflictsRef.current);
  }

  const refresh = useCallback(async () => {
    if (!active()) return;
    read.current?.abort();
    const request = new AbortController();
    read.current = request;
    setError("");
    const previousWrite = assessmentWrites.get(key);
    setReadState(previousWrite ? "waiting" : "loading");
    try {
      if (previousWrite) {
        // Preserve the pending receipt until this editor can reconcile with an authorized read.
        await previousWrite.catch((failure: unknown) => {
          if (expired(failure)) throw failure;
        });
        if (!active() || request.signal.aborted) return;
        setReadState("loading");
      }
      const edit = readPending(key);
      const result = await assessmentQuestionManagementApi.snapshot(activityId, request.signal);
      if (!active() || request.signal.aborted) return;
      const settings = result.settings;
      const current = currentSettings.current;
      const baseline = settingsDraft(settings);
      const matches = edit !== null && matchesAssessmentEdit(settings, edit);
      const intended = edit ? settingsDraft({ ...(current?.saved ?? settings), ...edit }) : current?.draft;
      const next = intended && current ? keepSettingsEdits(baseline, settingsDraft(current.saved), intended)
        : { draft: edit && !matches ? settingsDraft({ ...settings, ...edit }) : baseline, conflicts: [] };
      // A second read of the same competing value must keep an unresolved explicit choice.
      const overlaps = new Map(conflictsRef.current.map(item => [item.field, item]));
      for (const item of next.conflicts) overlaps.set(item.field, item);
      installSettings(settings, next.draft, matches ? [] : [...overlaps.values()]
        .filter(item => next.draft[item.field] !== baseline[item.field])
        .map(item => ({ field: item.field, mine: next.draft[item.field], saved: baseline[item.field] })));
      setSnapshot(result);
      setQuestionChange(questionPending(questionKey));
      if (edit) {
        remember(null);
        setNotice(matches ? "The stored settings match your submitted changes." :
          "The stored settings differ. Your submitted changes are still in the form for review.");
      }
      setReadState("ready");
    } catch (failure) {
      if (request.signal.aborted) return;
      if (expired(failure)) setReadState("expired");
      else if (active()) {
        const unavailable = failure instanceof ApiError && (failure.status === 404 || failure.status === 403);
        if (unavailable) {
          pendingQuestions.delete(questionKey);
          setQuestionChange(questionPending(questionKey));
          setSnapshot(null);
        }
        setReadState(unavailable ? "unavailable" : "failed");
      }
    }
  }, [active, activityId, expired, installSettings, key, questionKey, remember]);

  useLayoutEffect(() => {
    mounted.current = true;
    void refresh();
    return () => {
      mounted.current = false;
      read.current?.abort();
    };
  }, [key, refresh]);

  async function save(event: FormEvent) {
    event.preventDefault();
    if (!active() || assessmentWrites.has(key) || pending || questionPending(questionKey) !== null ||
        !saved || !draft || readState !== "ready" || conflicts.length > 0) return;
    setNotice("");
    setError("");
    let changes: AssessmentEdit;
    try {
      changes = assessmentSettingsInput(draft, saved);
    } catch (failure) {
      setError(assessmentValidationMessage(failure));
      return;
    }
    if (Object.keys(changes).length === 0) return;

    setBusy(true);
    remember(changes);
    const write = assessmentManagementApi.edit(activityId, changes, saved.revision, sessionId);
    assessmentWrites.set(key, write);
    let refreshQuestions = false;
    try {
      const result = await write;
      if (!active()) return;
      installSettings(result, settingsDraft(result), []);
      remember(null);
      setNotice("Assessment settings saved.");
      refreshQuestions = true;
    } catch (failure) {
      if (expired(failure)) setReadState("expired");
      if (!active()) return;
      if (definiteAssessmentRejection(failure)) {
        remember(null);
        setError(failure.message);
      } else if (failure instanceof ApiError && failure.status === 412) {
        setError("The saved settings changed. Check them before saving your draft again.");
      } else {
        setError("The save is unconfirmed. Check the saved settings before making further changes.");
      }
    } finally {
      assessmentWrites.delete(key);
      if (active()) setBusy(false);
    }
    if (refreshQuestions && active()) await refresh();
  }

  async function writeQuestion(change: QuestionChange, retry = false) {
    if (!active() || assessmentWrites.has(key) || pending || !snapshot || readState !== "ready" ||
        snapshot.readOnlyReasons.length > 0) return false;
    const previous = questionPending(questionKey);
    if (retry ? previous !== change || change.kind !== "create" || change.revision !== snapshot.settings.revision : previous !== null)
      return false;

    keepQuestionPending(questionKey, change, sessionId);
    setQuestionChange(change);
    setQuestionBusy(true);
    setQuestionError("");
    setQuestionNotice("");
    let rejected = false;
    const write = assessmentQuestionManagementApi.write(activityId, change, sessionId).then(
      () => { if (sameSession()) keepQuestionPending(questionKey, null, sessionId); },
      (failure: unknown) => {
        rejected = !retry && failure instanceof ApiError && (failure.status === 400 || failure.status === 413);
        if (rejected && sameSession()) keepQuestionPending(questionKey, null, sessionId);
        throw failure;
      },
    );
    assessmentWrites.set(key, write);
    let confirmed = false;
    try {
      await write;
      confirmed = true;
      if (active()) setQuestionNotice(change.kind === "remove" ? "Question removed." :
        change.kind === "reorder" ? "Question order saved." : "Question saved.");
    } catch (failure) {
      if (active()) setQuestionError(failure instanceof ApiError && (rejected || [404, 409, 412].includes(failure.status))
        ? failure.message : "The question change is unconfirmed. Check the saved questions before writing again.");
    } finally {
      assessmentWrites.delete(key);
      if (active()) {
        setQuestionChange(questionPending(questionKey));
        setQuestionBusy(false);
      }
    }
    if (!rejected && active()) await refresh();
    return confirmed;
  }

  function dismissQuestionChange() {
    if (!active() || assessmentWrites.has(key) || readState !== "ready") return;
    keepQuestionPending(questionKey, null, sessionId);
    setQuestionChange(null);
    setQuestionError("");
  }

  const oldTiming = saved && (typeof saved.timeLimitMinutes !== "number" || !Number.isInteger(saved.timeLimitMinutes) ||
    saved.timeLimitMinutes < 1 || saved.timeLimitMinutes > 1440);
  const oldAllowance = saved && (saved.maxAttempts < 1 || saved.maxAttempts > 100);

  return <section className="mx-auto max-w-3xl space-y-5 py-4">
    <Button asChild variant="outline"><Link to={returnPath}>{moduleId && courseId ? "Back to module activities" : "Back to courses"}</Link></Button>
    <h1 className="text-2xl font-semibold">Assessment settings</h1>
    {readState === "loading" && <LoadingState label="Loading assessment..." />}
    {readState === "waiting" && <LoadingState label="Waiting for the previous assessment save..." />}
    {readState === "unavailable" && <ErrorState message="This assessment is unavailable." onRetry={refresh} />}
    {readState === "failed" && <ErrorState message="Could not load the assessment." onRetry={refresh} />}
    {readState === "expired" && <ErrorState message="Your session has expired. Log out and sign in again." />}
    {readState === "ready" && saved && draft && <>
      <div className="flex flex-wrap items-center gap-2">
        <h2 className="break-words text-lg font-semibold">{saved.title}</h2>
        <Badge variant={saved.isPublished ? "success" : "outline"}>{saved.isPublished ? "Published" : "Unpublished"}</Badge>
        <Badge variant="outline">{saved.passwordRequired ? "Password required" : "No password"}</Badge>
      </div>
      {(oldTiming || oldAllowance) && <p className="text-sm text-muted-foreground">
        {oldTiming && (typeof saved.timeLimitMinutes === "number" && saved.timeLimitMinutes <= 0
          ? `Existing assessment is untimed (stored value ${saved.timeLimitMinutes}). `
          : `Existing time limit is ${saved.timeLimitMinutes}. `)}
        {oldAllowance && `Existing maximum attempts is ${saved.maxAttempts}. `}
        You can leave existing values as they are when editing other settings.
      </p>}
      {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
      {notice && <p role="status" className="text-sm">{notice}</p>}
      {!stored && <p role="status" className="text-sm text-muted-foreground">Pending settings may be lost on reload because session storage is unavailable.</p>}
      {conflicts.length > 0 && <div className="space-y-2 rounded-lg border p-3 text-sm">
        <p>Saved settings changed while your edits were open.</p>
        {conflicts.map(item => <div key={item.field} className="break-words">
          <p className="font-medium">{settingsLabels[item.field]}</p>
          <p className="whitespace-pre-wrap">Saved value: {String(item.saved) || "(empty)"}</p>
          <p className="whitespace-pre-wrap">Your value: {String(item.mine) || "(empty)"}</p>
        </div>)}
        <div className="flex flex-wrap gap-2">
          <Button type="button" variant="outline" onClick={() => installSettings(saved, draft, [])}>Keep my settings changes</Button>
          <Button type="button" variant="outline" onClick={() => {
            const next = { ...draft };
            for (const item of conflicts) Object.assign(next, { [item.field]: item.saved });
            installSettings(saved, next, []);
          }}>Use saved values for conflicts</Button>
        </div>
      </div>}
      <form aria-label="Edit assessment settings" className="space-y-4" onSubmit={(event) => void save(event)}>
        <AssessmentSettingsFields prefix="edit-assessment" draft={draft} onChange={updateSettings}
          disabled={busy || questionBusy || pending !== null || questionChange !== null || conflicts.length > 0} />
        <div className="flex flex-wrap gap-2">
          <Button type="submit" disabled={busy || questionBusy || pending !== null || questionChange !== null || conflicts.length > 0}>
            {busy ? "Saving settings..." : "Save settings"}
          </Button>
          {pending && !busy && <Button type="button" variant="outline" onClick={refresh}>Check saved settings</Button>}
        </div>
      </form>
    </>}
    {snapshot && <div hidden={readState === "unavailable" || readState === "expired" || readState === "failed"}>
      <AssessmentQuestionsPanel snapshot={snapshot} pending={questionChange} busy={questionBusy}
        disabled={readState !== "ready" || busy || pending !== null} notice={questionNotice} error={questionError}
        onWrite={writeQuestion} onDismiss={dismissQuestionChange} onRefresh={() => void refresh()} />
    </div>}
  </section>;
}
