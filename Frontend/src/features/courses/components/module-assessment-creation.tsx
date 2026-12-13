import { useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { Link } from "react-router-dom";
import { z } from "zod";
import { Button } from "@/components/ui/button";
import { useAuth } from "@/features/auth/auth-context";
import { ApiError, getBaseUrl, getToken } from "@/lib/api-client";
import {
  assessmentCreationSchema, assessmentManagementApi, definiteAssessmentRejection,
  type ManagedAssessment,
} from "@/features/assessments/assessment-management-api";
import {
  assessmentDraftSchema, assessmentSettingsInput, assessmentValidationMessage, AssessmentSettingsFields,
  emptyAssessmentDraft, settingsDraft, type AssessmentDraft,
} from "@/features/assessments/components/assessment-settings-fields";

const pendingSchema = z.object({ request: assessmentCreationSchema, conflict: z.boolean() });
type PendingCreation = z.infer<typeof pendingSchema>;
const pendingFallback = new Map<string, PendingCreation | null>();
const draftFallback = new Map<string, AssessmentDraft | null>();

function readStored<T>(key: string, schema: z.ZodType<T>, fallback: Map<string, T | null>) {
  if (fallback.has(key)) return { value: fallback.get(key) ?? null, stored: false };
  try {
    const value = sessionStorage.getItem(key);
    return { value: value === null ? null : schema.parse(JSON.parse(value)), stored: true };
  } catch {
    return { value: null, stored: false };
  }
}

function store<T>(key: string, value: T | null, fallback: Map<string, T | null>) {
  try {
    if (value === null) sessionStorage.removeItem(key);
    else sessionStorage.setItem(key, JSON.stringify(value));
    fallback.delete(key);
    return true;
  } catch {
    fallback.set(key, value);
    return false;
  }
}

export function ModuleAssessmentCreation({ moduleId, courseId, accountId, token, disabled, open, onClose,
  editorPath, onBusy, onRecoveryChange, onSaved }: {
  moduleId: string; courseId: string; accountId: string; token: string; disabled: boolean; open: boolean;
  onClose: () => void; editorPath: (activityId: string) => string; onBusy: (busy: boolean) => void;
  onRecoveryChange: (pending: boolean) => void; onSaved: (created: boolean) => void;
}) {
  const { logout } = useAuth();
  const key = `vp-lms.assessment-creation:${JSON.stringify([getBaseUrl(), accountId, courseId, moduleId])}`;
  const draftKey = `${key}:draft`;
  const [initial] = useState(() => readStored(key, pendingSchema, pendingFallback));
  const [initialDraft] = useState(() => readStored(draftKey, assessmentDraftSchema, draftFallback));
  const [pending, setPending] = useState(initial.value);
  const [pendingStored, setPendingStored] = useState(initial.stored);
  const [draftStored, setDraftStored] = useState(initialDraft.stored);
  const [draft, setDraft] = useState(() => initialDraft.value ??
    (initial.value ? settingsDraft(initial.value.request) : emptyAssessmentDraft));
  const [canRetry, setCanRetry] = useState(false);
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [saved, setSaved] = useState<ManagedAssessment | null>(null);
  const [busy, setBusy] = useState(false);
  const mounted = useRef(false);
  const inFlight = useRef(false);
  const newerDraft = useRef(initialDraft.value !== null);
  const active = () => mounted.current && getToken() === token;

  useLayoutEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);
  useLayoutEffect(() => onRecoveryChange(pending !== null), [pending, onRecoveryChange]);

  function remember(value: PendingCreation | null) {
    setPending(value);
    setPendingStored(store(key, value, pendingFallback));
  }

  async function run(action: () => Promise<void>) {
    if (!active() || disabled || inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    onBusy(true);
    setError("");
    setNotice("");
    try {
      await action();
    } finally {
      inFlight.current = false;
      if (mounted.current && (getToken() === token || getToken() === null)) {
        setBusy(false);
        onBusy(false);
      }
    }
  }

  function signOutIfExpired(failure: unknown) {
    if (mounted.current && getToken() === null && failure instanceof ApiError && failure.status === 401) logout();
  }

  function confirm(result: ManagedAssessment) {
    remember(null);
    setCanRetry(false);
    setSaved(result);
    if (!newerDraft.current) {
      setDraft(emptyAssessmentDraft);
      onClose();
    }
    setNotice(`Saved assessment: ${result.title}.`);
    onSaved(true);
  }

  async function send(operation: PendingCreation, retry: boolean) {
    setCanRetry(false);
    try {
      const result = await assessmentManagementApi.create(moduleId, operation.request);
      if (active()) confirm(result);
    } catch (failure) {
      signOutIfExpired(failure);
      if (!active()) return;
      if (failure instanceof ApiError && failure.status === 409) {
        remember({ ...operation, conflict: true });
        setError(failure.message);
      } else if (definiteAssessmentRejection(failure)) {
        remember(retry ? { ...operation, conflict: true } : null);
        setError(failure.message);
      } else {
        setError("Creation is unconfirmed. Check creation before retrying.");
      }
    }
  }

  function create(event: FormEvent) {
    event.preventDefault();
    if (pending || disabled || inFlight.current) return;
    if (typeof crypto.randomUUID !== "function") {
      setError("Open the site on localhost or HTTPS to generate a creation UUID.");
      return;
    }
    try {
      const request = assessmentCreationSchema.parse({ ...assessmentSettingsInput(draft), creationOperationId: crypto.randomUUID() });
      void run(async () => {
        setSaved(null);
        newerDraft.current = false;
        setDraftStored(store(draftKey, null, draftFallback));
        const operation = { request, conflict: false };
        remember(operation);
        await send(operation, false);
      });
    } catch (failure) {
      setError(assessmentValidationMessage(failure));
    }
  }

  function check(operation: PendingCreation) {
    void run(async () => {
      setCanRetry(false);
      try {
        const result = await assessmentManagementApi.recover(moduleId, operation.request.creationOperationId);
        if (!active()) return;
        if (operation.conflict) setNotice("Review the activity list before clearing this conflict.");
        else if (result) confirm(result);
        else {
          setNotice("No assessment was found for this operation. The original request may still finish.");
          setCanRetry(true);
        }
      } catch (failure) {
        signOutIfExpired(failure);
        if (!active()) return;
        if (failure instanceof ApiError && failure.status === 409) {
          remember({ ...operation, conflict: true });
          setError(failure.message);
        } else setError("Could not check creation. The original request is still pending.");
      }
    });
  }

  return <>
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {saved && (disabled || busy ? <Button type="button" variant="outline" disabled>Open saved assessment</Button> :
      <Button asChild variant="outline"><Link to={editorPath(saved.id)}>Open saved assessment</Link></Button>)}
    {(!pendingStored || !draftStored) && <p role="status" className="text-sm text-muted-foreground">
      Session storage is unavailable. Pending creation or the newer draft may be lost on reload.
    </p>}
    {pending && <div className="space-y-2 rounded-md border border-warning/40 bg-warning/10 p-3 text-sm">
      <p className="font-medium">{pending.conflict ? "Conflicting assessment creation" : "Pending assessment creation"} — {pending.request.title}</p>
      <div className="flex flex-wrap gap-2">
        <Button type="button" variant="outline" disabled={disabled || busy} onClick={() => check(pending)}>Check creation</Button>
        {canRetry && !pending.conflict && <Button type="button" disabled={disabled || busy}
          onClick={() => void run(() => send(pending, true))}>Retry original creation</Button>}
        {pending.conflict && <Button type="button" variant="outline" disabled={disabled || busy} onClick={() => {
          if (!active() || inFlight.current) return;
          remember(null);
          setError("");
          setNotice("Conflict cleared. Review the activity list before creating another assessment.");
          onSaved(false);
        }}>Clear conflicting request</Button>}
      </div>
    </div>}
    <form id="new-assessment-form" aria-label="Create assessment" hidden={!open}
      className="max-w-3xl space-y-4 border-t pt-4" onSubmit={create}>
      <h5 className="font-semibold">New assessment</h5>
      <AssessmentSettingsFields prefix="new-assessment" draft={draft} disabled={disabled} onChange={(next) => {
        setDraft(next);
        if (pending || newerDraft.current) {
          newerDraft.current = true;
          setDraftStored(store(draftKey, next, draftFallback));
        }
      }} />
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={disabled || busy || pending !== null}>Create unpublished assessment</Button>
        <Button type="button" variant="ghost" disabled={disabled || busy} onClick={onClose}>Close assessment form</Button>
      </div>
    </form>
  </>;
}
