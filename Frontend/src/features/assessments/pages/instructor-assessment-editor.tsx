import { useCallback, useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { Link, useParams, useSearchParams } from "react-router-dom";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { useInstructorReviewSession } from "@/features/courses/hooks/use-instructor-review-session";
import { ApiError, getBaseUrl, getStoredUser, getToken } from "@/lib/api-client";
import { ErrorState, LoadingState } from "@/shared/components/api-states";
import {
  assessmentEditSchema, assessmentManagementApi, definiteAssessmentRejection, matchesAssessmentEdit,
  type AssessmentEdit, type ManagedAssessment,
} from "../assessment-management-api";
import {
  assessmentSettingsInput, assessmentValidationMessage, AssessmentSettingsFields, settingsDraft, type AssessmentDraft,
} from "../components/assessment-settings-fields";

const pendingEdits = new Map<string, AssessmentEdit | null>();
// A route instance can disappear while the request is still acquiring antiforgery or saving.
const settingsWrites = new Map<string, Promise<ManagedAssessment>>();

function readPending(key: string) {
  if (pendingEdits.has(key)) return pendingEdits.get(key) ?? null;
  try {
    const stored = sessionStorage.getItem(key);
    return stored === null ? null : assessmentEditSchema.parse(JSON.parse(stored));
  } catch {
    return null;
  }
}

export function InstructorAssessmentEditor() {
  const { activityId } = useParams<{ activityId: string }>();
  const token = useInstructorReviewSession();
  const accountId = getStoredUser()?.id;
  if (!activityId || !token || !accountId) return <p>Assessment details are unavailable.</p>;
  return <AssessmentEditor key={JSON.stringify([token, activityId])} activityId={activityId} token={token} accountId={accountId} />;
}

function AssessmentEditor({ activityId, token, accountId }: { activityId: string; token: string; accountId: string }) {
  const [context] = useSearchParams();
  const courseId = context.get("course");
  const moduleId = context.get("module");
  const key = `vp-lms.assessment-settings:${JSON.stringify([getBaseUrl(), accountId, activityId])}`;
  const [saved, setSaved] = useState<ManagedAssessment | null>(null);
  const [draft, setDraft] = useState<AssessmentDraft | null>(null);
  const [pending, setPending] = useState(() => readPending(key));
  const [readState, setReadState] = useState<"loading" | "waiting" | "ready" | "failed" | "unavailable" | "expired">("loading");
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [stored, setStored] = useState(true);
  const mounted = useRef(false);
  const read = useRef<AbortController | null>(null);
  const active = useCallback(() => mounted.current && getToken() === token, [token]);
  const expired = useCallback((failure: unknown) => mounted.current && getToken() === null &&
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

  const refresh = useCallback(async () => {
    if (!active()) return;
    read.current?.abort();
    const request = new AbortController();
    read.current = request;
    setError("");
    const previousWrite = settingsWrites.get(key);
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
      const result = await assessmentManagementApi.detail(activityId, request.signal);
      if (!active() || request.signal.aborted) return;
      setSaved(result);
      const matches = edit !== null && matchesAssessmentEdit(result, edit);
      setDraft(settingsDraft(edit && !matches ? { ...result, ...edit } : result));
      if (edit) {
        remember(null);
        setNotice(matches ? "The stored settings match your submitted changes." :
          "The stored settings differ. Your submitted changes are still in the form for review.");
      }
      setReadState("ready");
    } catch (failure) {
      if (request.signal.aborted) return;
      if (expired(failure)) setReadState("expired");
      else if (active()) setReadState(failure instanceof ApiError && failure.status === 404 ? "unavailable" : "failed");
    }
  }, [active, activityId, expired, key, remember]);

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
    if (!active() || settingsWrites.has(key) || pending || !saved || !draft || readState !== "ready") return;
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
    const write = assessmentManagementApi.edit(activityId, changes, saved.revision);
    settingsWrites.set(key, write);
    try {
      const result = await write;
      if (!active()) return;
      setSaved(result);
      setDraft(settingsDraft(result));
      remember(null);
      setNotice("Assessment settings saved.");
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
      settingsWrites.delete(key);
      if (active()) setBusy(false);
    }
  }

  const oldTiming = saved && (typeof saved.timeLimitMinutes !== "number" || !Number.isInteger(saved.timeLimitMinutes) ||
    saved.timeLimitMinutes < 1 || saved.timeLimitMinutes > 1440);
  const oldAllowance = saved && (saved.maxAttempts < 1 || saved.maxAttempts > 100);

  return <section className="mx-auto max-w-3xl space-y-5 py-4">
    <Button asChild variant="outline"><Link to={returnPath}>{moduleId && courseId ? "Back to module activities" : "Back to courses"}</Link></Button>
    <h1 className="text-2xl font-semibold">Assessment settings</h1>
    {readState === "loading" && <LoadingState label="Loading assessment settings..." />}
    {readState === "waiting" && <LoadingState label="Waiting for the previous settings save..." />}
    {readState === "unavailable" && <ErrorState message="This assessment is unavailable." onRetry={refresh} />}
    {readState === "failed" && <ErrorState message="Could not load assessment settings." onRetry={refresh} />}
    {readState === "expired" && <ErrorState message="Your session has expired. Log out and sign in again." />}
    {readState === "ready" && saved && draft && <>
      <div className="flex flex-wrap items-center gap-2">
        <h2 className="break-words text-lg font-semibold">{saved.title}</h2>
        <Badge variant={saved.isPublished ? "success" : "outline"}>{saved.isPublished ? "Published" : "Unpublished"}</Badge>
        <Badge variant="outline">{saved.passwordRequired ? "Password required" : "No password"}</Badge>
      </div>
      <p className="text-sm text-muted-foreground">Question authoring and publication controls are unavailable in this editor.</p>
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
      <form aria-label="Edit assessment settings" className="space-y-4" onSubmit={(event) => void save(event)}>
        <AssessmentSettingsFields prefix="edit-assessment" draft={draft} onChange={setDraft} disabled={busy || pending !== null} />
        <div className="flex flex-wrap gap-2">
          <Button type="submit" disabled={busy || pending !== null}>{busy ? "Saving settings..." : "Save settings"}</Button>
          {pending && !busy && <Button type="button" variant="outline" onClick={refresh}>Check saved settings</Button>}
        </div>
      </form>
    </>}
  </section>;
}
