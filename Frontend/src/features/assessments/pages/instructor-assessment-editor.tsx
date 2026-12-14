import { useCallback, useLayoutEffect, useRef, useState, useSyncExternalStore, type FormEvent } from "react";
import { Link, useParams, useSearchParams } from "react-router-dom";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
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
type AccessChange = "publication" | "password";
const accessMarkers = new Map<string, AccessChange | null>();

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

function readAccessMarker(key: string): AccessChange | null {
  if (accessMarkers.has(key)) return accessMarkers.get(key) ?? null;
  try {
    const marker = sessionStorage.getItem(key);
    return marker === "publication" || marker === "password" ? marker : null;
  } catch {
    return null;
  }
}

function keepAccessMarker(key: string, change: AccessChange | null) {
  try {
    if (change) sessionStorage.setItem(key, change);
    else sessionStorage.removeItem(key);
    accessMarkers.delete(key);
  } catch {
    accessMarkers.set(key, change);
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
  const accessKey = `vp-lms.assessment-access-pending:${scope}`;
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
  const [questionDraftOpen, setQuestionDraftOpen] = useState(false);
  const [password, setPassword] = useState("");
  const [accessBusy, setAccessBusy] = useState<AccessChange | null>(null);
  const [accessPending, setAccessPending] = useState(() => readAccessMarker(accessKey));
  const [passwordReview, setPasswordReview] = useState(false);
  const [accessError, setAccessError] = useState("");
  const [accessNotice, setAccessNotice] = useState("");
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
      const result = await assessmentQuestionManagementApi.snapshot(activityId, sessionId, request.signal);
      if (!active() || request.signal.aborted) return;
      const access = readAccessMarker(accessKey);
      const status = access === "password"
        ? await assessmentManagementApi.passwordStatus(activityId, sessionId, request.signal) : null;
      if (!active() || request.signal.aborted) return;
      const settings = status ? { ...result.settings, ...status } : result.settings;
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
      setSnapshot({ ...result, settings });
      setQuestionChange(questionPending(questionKey));
      if (access === "publication") {
        keepAccessMarker(accessKey, null);
        setAccessNotice(`The saved assessment is currently ${settings.isPublished ? "published" : "unpublished"}.`);
      }
      setAccessPending(readAccessMarker(accessKey));
      setPasswordReview(access === "password");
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
  }, [accessKey, active, activityId, expired, installSettings, key, questionKey, remember, sessionId]);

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
    if (!active() || assessmentWrites.has(key) || readAccessMarker(accessKey) || pending || questionPending(questionKey) !== null ||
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
    if (Object.keys(changes).length === 0) {
      installSettings(saved, settingsDraft(saved), []);
      return;
    }

    setAccessError("");
    setAccessNotice("");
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
    if (!active() || assessmentWrites.has(key) || readAccessMarker(accessKey) || pending || !snapshot || readState !== "ready" ||
        snapshot.readOnlyReasons.length > 0) return false;
    const previous = questionPending(questionKey);
    if (retry ? previous !== change || (change.kind !== "create" && change.kind !== "copy") ||
      change.revision !== snapshot.settings.revision : previous !== null)
      return false;

    setAccessError("");
    setAccessNotice("");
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
      if (active()) setQuestionNotice(change.kind === "copy" ? "Bank questions copied." :
        change.kind === "remove" ? "Question removed." : change.kind === "reorder" ? "Question order saved." :
        change.kind === "ungroup" ? "Ungrouped questions saved." :
        change.kind === "membership" ? "Group membership saved." :
        change.kind === "removeGroup" ? "Group removed." :
        change.kind === "createGroup" || change.kind === "editGroup" || change.kind === "reorderGroup" ? "Groups saved." : "Question saved.");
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

  const baseline = saved ? settingsDraft(saved) : null;
  const settingsDirty = baseline !== null && draft !== null && (Object.keys(settingsLabels) as (keyof AssessmentDraft)[])
    .some(field => draft[field] !== baseline[field]);
  const accessBlocked = readState !== "ready" || accessBusy !== null || accessPending !== null;
  const accessDisabled = accessBlocked || busy || questionBusy || pending !== null || questionChange !== null;
  const publishNeedsDraftReview = settingsDirty || questionDraftOpen || conflicts.length > 0 || password.length > 0;
  const frozenInvalid = snapshot?.publicationIssue &&
    snapshot.readOnlyReasons.includes("attemptHistory");

  async function changeAccess(kind: AccessChange, request: () => Promise<unknown>, confirmedMessage: string) {
    if (!active() || accessDisabled || assessmentWrites.has(key) || readAccessMarker(accessKey) ||
        readPending(key) || questionPending(questionKey) !== null) return;
    setAccessError("");
    setAccessNotice("");
    setPasswordReview(false);
    if (kind === "password") setPassword("");
    keepAccessMarker(accessKey, kind);
    setAccessPending(kind);
    setAccessBusy(kind);

    // The registry holds only completion. Password text is used by the initiating request.
    const write = request().then(() => {
      if (sameSession()) keepAccessMarker(accessKey, null);
    }, (failure: unknown) => {
      const rejected = failure instanceof ApiError && [400, 403, 404, 409, 413, 428, 429].includes(failure.status);
      if (rejected && sameSession()) keepAccessMarker(accessKey, null);
      throw failure;
    });
    assessmentWrites.set(key, write);
    let shouldRefresh = true;
    try {
      await write;
      if (active()) setAccessNotice(confirmedMessage);
    } catch (failure) {
      if (!active()) return;
      const uncertain = readAccessMarker(accessKey) !== null;
      shouldRefresh = uncertain || kind === "publication";
      if (kind === "password") {
        setAccessError(uncertain ? "The password change is unconfirmed. Check the saved protection status." :
          failure instanceof ApiError && failure.status === 429 ? "Too many password changes. Try again in a minute." :
          "The password change was rejected. Check your access and try again.");
      } else if (failure instanceof ApiError && failure.status === 412) {
        setAccessError("The assessment changed before publication could be updated. Review its current state.");
      } else {
        setAccessError(uncertain ? "The publication change is unconfirmed. Review the saved publication state before continuing." :
          failure instanceof ApiError ? failure.message : "The publication change was rejected.");
      }
    } finally {
      assessmentWrites.delete(key);
      if (active()) {
        setAccessPending(readAccessMarker(accessKey));
        setAccessBusy(null);
      }
    }
    if (shouldRefresh && active()) await refresh();
  }

  function publish(isPublished: boolean) {
    if (!saved || saved.isPublished === isPublished || (isPublished && publishNeedsDraftReview)) return;
    void changeAccess("publication", () => assessmentManagementApi.publish(activityId, isPublished, saved.revision, sessionId),
      isPublished ? "Assessment published." : "Assessment unpublished.");
  }

  function savePassword(event: FormEvent) {
    event.preventDefault();
    if (password.length === 0) {
      setAccessError("Enter an assessment password.");
      return;
    }
    void changeAccess("password", () => assessmentManagementApi.setPassword(activityId, password, sessionId),
      "Password protection saved.");
  }

  function acknowledgePassword() {
    if (!active() || readState !== "ready" || !passwordReview || assessmentWrites.has(key) ||
        readAccessMarker(accessKey) !== "password") return;
    keepAccessMarker(accessKey, null);
    setPasswordReview(false);
    setAccessPending(null);
    setAccessError("");
    setAccessNotice("");
  }

  const oldTiming = saved && (typeof saved.timeLimitMinutes !== "number" || !Number.isInteger(saved.timeLimitMinutes) ||
    saved.timeLimitMinutes < 1 || saved.timeLimitMinutes > 1440);
  const oldAllowance = saved && (saved.maxAttempts < 1 || saved.maxAttempts > 100);

  return <section className="mx-auto max-w-3xl space-y-5 py-4">
    <Button asChild variant="outline"><Link to={returnPath}>{moduleId && courseId ? "Back to module activities" : "Back to courses"}</Link></Button>
    <h1 className="text-2xl font-semibold">Assessment settings</h1>
    {readState === "loading" && <LoadingState label="Loading assessment..." />}
    {readState === "waiting" && <LoadingState label="Waiting for the previous assessment change..." />}
    {readState === "unavailable" && <ErrorState message="This assessment is unavailable." onRetry={refresh} />}
    {readState === "failed" && <ErrorState message="Could not load the assessment." onRetry={refresh} />}
    {readState === "expired" && <ErrorState message="Your session has expired. Log out and sign in again." />}
    {readState === "ready" && saved && draft && <>
      <div className="flex flex-wrap items-center gap-2">
        <h2 className="break-words text-lg font-semibold">{saved.title}</h2>
        <Badge variant={saved.isPublished ? "success" : "outline"}>{saved.isPublished ? "Published" : "Unpublished"}</Badge>
        <Badge variant="outline">{saved.passwordRequired ? "Password required" : "No password"}</Badge>
      </div>
      {accessError && <p role="alert" className="text-sm text-destructive">{accessError}</p>}
      {accessNotice && <p role="status" className="text-sm">{accessNotice}</p>}
      {accessBusy && <p role="status" className="text-sm">
        {accessBusy === "publication" ? "Updating publication..." : "Updating password protection..."}
      </p>}
      <section aria-labelledby="assessment-publication-heading" className="space-y-3 rounded-lg border p-4">
        <h2 id="assessment-publication-heading" className="font-semibold">Publication</h2>
        <p className="text-sm text-muted-foreground">
          Enrolled students can access a published assessment while its course and module are published. Start rules still apply.
        </p>
        {snapshot?.publicationIssue && snapshot.publicationIssue.message !== accessError &&
          <p className="text-sm text-destructive" role="status">{snapshot.publicationIssue.message}</p>}
        {frozenInvalid && saved.isPublished && <p className="text-sm text-muted-foreground">
          The questions are read-only. If you unpublish this assessment, you may be unable to publish it again.
        </p>}
        {saved.isPublished ? <AlertDialog>
          <AlertDialogTrigger asChild><Button type="button" variant="outline" disabled={accessDisabled}>Unpublish</Button></AlertDialogTrigger>
          <AlertDialogContent>
            <AlertDialogHeader>
              <AlertDialogTitle>Unpublish assessment?</AlertDialogTitle>
              <AlertDialogDescription>
                Student access will be interrupted. Saved work and results are kept, and attempt deadlines continue.
                {frozenInvalid && " The questions are read-only and the assessment may be ineligible for republication."}
              </AlertDialogDescription>
            </AlertDialogHeader>
            <AlertDialogFooter>
              <AlertDialogCancel>Cancel</AlertDialogCancel>
              <AlertDialogAction disabled={accessDisabled} onClick={() => publish(false)}>Unpublish assessment</AlertDialogAction>
            </AlertDialogFooter>
          </AlertDialogContent>
        </AlertDialog> : <>
          <Button type="button" disabled={accessDisabled || publishNeedsDraftReview} onClick={() => publish(true)}>Publish</Button>
          {publishNeedsDraftReview && <p className="text-sm text-muted-foreground">
            Save or discard open settings, question or password changes before publishing.
          </p>}
        </>}
      </section>
      <section aria-labelledby="assessment-password-heading" className="space-y-3 rounded-lg border p-4">
        <h2 id="assessment-password-heading" className="font-semibold">Assessment password</h2>
        <p className="text-sm text-muted-foreground">
          {saved.passwordRequired ? "Password protection is enabled." : "Password protection is disabled."}
          {" "}Protection applies to new attempts and retakes. Students can resume their active attempts without a password.
        </p>
        {passwordReview && <div className="space-y-2 rounded-md border p-3 text-sm">
          <p>The saved status shows that protection is {saved.passwordRequired ? "enabled" : "disabled"}.
            The status cannot confirm which password was saved or whether the earlier request caused the change.
            An earlier request may still finish. Enter the password again if you choose to set or replace it.</p>
          <Button type="button" variant="outline" onClick={acknowledgePassword}>Acknowledge and continue</Button>
        </div>}
        <form aria-label="Change assessment password" autoComplete="off" className="space-y-2" onSubmit={savePassword}>
          <Label htmlFor="edit-assessment-password">New password</Label>
          <Input id="edit-assessment-password" type="password" autoComplete="off" value={password}
            disabled={accessDisabled} onChange={event => setPassword(event.target.value)} />
          <div className="flex flex-wrap gap-2">
            <Button type="submit" variant="outline" disabled={accessDisabled}>
              {saved.passwordRequired ? "Replace password" : "Set password"}
            </Button>
            {password && <Button type="button" variant="ghost" disabled={accessDisabled} onClick={() => setPassword("")}>
              Clear password draft
            </Button>}
            {saved.passwordRequired && <AlertDialog>
              <AlertDialogTrigger asChild><Button type="button" variant="outline" disabled={accessDisabled}>Remove protection</Button></AlertDialogTrigger>
              <AlertDialogContent>
                <AlertDialogHeader>
                  <AlertDialogTitle>Remove password protection?</AlertDialogTitle>
                  <AlertDialogDescription>Eligible students will be able to start a new attempt without a password.</AlertDialogDescription>
                </AlertDialogHeader>
                <AlertDialogFooter>
                  <AlertDialogCancel>Cancel</AlertDialogCancel>
                  <AlertDialogAction disabled={accessDisabled} onClick={() => void changeAccess("password",
                    () => assessmentManagementApi.setPassword(activityId, "", sessionId), "Password protection removed.")}>
                    Remove password protection
                  </AlertDialogAction>
                </AlertDialogFooter>
              </AlertDialogContent>
            </AlertDialog>}
          </div>
        </form>
      </section>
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
          disabled={accessBlocked || busy || questionBusy || pending !== null || questionChange !== null || conflicts.length > 0} />
        <div className="flex flex-wrap gap-2">
          <Button type="submit" disabled={accessBlocked || busy || questionBusy || pending !== null || questionChange !== null || conflicts.length > 0}>
            {busy ? "Saving settings..." : "Save settings"}
          </Button>
          {settingsDirty && <Button type="button" variant="ghost" disabled={accessDisabled}
            onClick={() => installSettings(saved, settingsDraft(saved), [])}>Discard settings changes</Button>}
          {pending && !busy && <Button type="button" variant="outline" onClick={refresh}>Check saved settings</Button>}
        </div>
      </form>
    </>}
    {snapshot && <div hidden={readState === "unavailable" || readState === "expired" || readState === "failed"}>
      <AssessmentQuestionsPanel snapshot={snapshot} pending={questionChange} busy={questionBusy} sessionId={sessionId}
        disabled={accessBlocked || busy || pending !== null} notice={questionNotice} error={questionError}
        onWrite={writeQuestion} onDismiss={dismissQuestionChange} onRefresh={() => void refresh()} onDraftOpenChange={setQuestionDraftOpen} />
    </div>}
  </section>;
}
