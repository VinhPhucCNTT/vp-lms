import { useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { Link } from "react-router-dom";
import { z } from "zod";
import { Button } from "@/components/ui/button";
import { ApiError, getBaseUrl } from "@/lib/api-client";
import { getApiSession } from "@/lib/api-session";
import { codingCreationSchema, codingManagementApi, type ManagedCoding } from "../api/coding-management-api";
import { CodingSettingsFields, emptyCodingDraft } from "./coding-settings-fields";

const pendingSchema = z.object({ request: codingCreationSchema, conflict: z.boolean() });
type Pending = z.infer<typeof pendingSchema>;
const fallback = new Map<string, Pending | null>();
const running = new Set<string>();

export function ModuleCodingCreation({ moduleId, courseId, token, open, disabled, onClose,
  editorPath, onBusy, onRecoveryChange, onSaved }: {
  moduleId: string; courseId: string; token: string; open: boolean; disabled: boolean;
  onClose: () => void; editorPath: (id: string) => string; onBusy: (busy: boolean) => void;
  onRecoveryChange: (pending: boolean) => void; onSaved: (created: boolean) => void;
}) {
  const key = "vp-lms.coding-creation:" + JSON.stringify([getBaseUrl(), getApiSession()?.user.id, courseId, moduleId]);
  const [pending, setPending] = useState<Pending | null>(() => {
    if (fallback.has(key)) return fallback.get(key) ?? null;
    try {
      const raw = sessionStorage.getItem(key);
      return raw ? pendingSchema.parse(JSON.parse(raw)) : null;
    } catch { return null; }
  });
  const [draft, setDraft] = useState(() => pending ? codingCreationSchema.omit({ creationOperationId: true }).parse(pending.request) : emptyCodingDraft);
  const [stored, setStored] = useState(!fallback.has(key));
  const [busy, setBusy] = useState(false);
  const [canRetry, setCanRetry] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [saved, setSaved] = useState<ManagedCoding | null>(null);
  const mounted = useRef(false);

  useLayoutEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);
  useLayoutEffect(() => onRecoveryChange(pending !== null), [pending, onRecoveryChange]);

  function remember(value: Pending | null) {
    setPending(value);
    try {
      if (value) sessionStorage.setItem(key, JSON.stringify(value));
      else sessionStorage.removeItem(key);
      fallback.delete(key);
      setStored(true);
    } catch {
      fallback.set(key, value);
      setStored(false);
    }
  }

  async function run(action: (session: string, active: () => boolean) => Promise<void>) {
    const session = getApiSession();
    if (!mounted.current || session?.token !== token || disabled) return;
    if (running.has(key)) {
      setError("A request for this module is still finishing. Check creation again shortly.");
      return;
    }
    const active = () => mounted.current && getApiSession()?.id === session.id;
    running.add(key);
    setBusy(true);
    onBusy(true);
    setError("");
    setNotice("");
    try { await action(session.id, active); }
    finally {
      running.delete(key);
      if (mounted.current) { setBusy(false); onBusy(false); }
    }
  }

  function confirm(result: ManagedCoding) {
    if (result.moduleId !== moduleId || result.courseId !== courseId || !result.id) throw new Error("Unexpected created problem.");
    remember(null);
    setCanRetry(false);
    setSaved(result);
    setDraft(emptyCodingDraft);
    onClose();
    onSaved(true);
  }

  async function send(operation: Pending, session: string, active: () => boolean, retry: boolean) {
    setCanRetry(false);
    try {
      const result = await codingManagementApi.create(moduleId, operation.request, session);
      if (active()) confirm(result);
    } catch (failure) {
      if (!active()) return;
      if (failure instanceof ApiError && [400, 403, 404, 409, 413].includes(failure.status)) {
        remember(retry || failure.status === 409 ? { ...operation, conflict: true } : null);
        setError(failure.message);
      } else setError("Creation is unconfirmed. Check the original operation before retrying.");
    }
  }

  function create(event: FormEvent) {
    event.preventDefault();
    if (pending || draft.languages?.length === 0) return;
    if (typeof crypto.randomUUID !== "function") {
      setError("Open the site on localhost or HTTPS to create a problem.");
      return;
    }
    const operation = { request: codingCreationSchema.parse({ ...draft, creationOperationId: crypto.randomUUID() }), conflict: false };
    void run(async (session, active) => {
      remember(operation);
      setSaved(null);
      await send(operation, session, active, false);
    });
  }

  return <>
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {!stored && <p role="status" className="text-sm">Pending creation may be lost on reload because session storage is unavailable.</p>}
    {saved && <Button asChild variant="outline"><Link to={editorPath(saved.id)}>Open saved problem</Link></Button>}
    {pending && <div className="space-y-2 rounded-md border p-3">
      <p>{pending.conflict ? "Conflicting creation" : "Pending creation"} · {pending.request.title}</p>
      <div className="flex flex-wrap gap-2">
        <Button variant="outline" disabled={disabled || busy} onClick={() => void run(async (session, active) => {
          setCanRetry(false);
          try {
            const result = await codingManagementApi.recover(moduleId, pending.request.creationOperationId, session);
            if (!active()) return;
            if (result.problem) confirm(result.problem);
            else { setNotice("No problem was found. The original request may still finish."); setCanRetry(true); }
          } catch (failure) {
            if (!active()) return;
            if (failure instanceof ApiError && failure.status === 409) remember({ ...pending, conflict: true });
            setError(failure instanceof Error ? failure.message : "Could not check creation.");
          }
        })}>Check creation</Button>
        {canRetry && !pending.conflict && <Button disabled={disabled || busy}
          onClick={() => void run((session, active) => send(pending, session, active, true))}>Retry original creation</Button>}
        {pending.conflict && <Button variant="outline" disabled={disabled || busy} onClick={() => {
          if (getApiSession()?.token !== token || running.has(key)) return;
          remember(null);
          setError("");
          onSaved(false);
        }}>Clear conflicting request</Button>}
      </div>
    </div>}
    <form hidden={!open} className="max-w-3xl space-y-4 border-t pt-4" id="new-coding-form"
      aria-label="Create coding problem" onSubmit={create}>
      <fieldset className="space-y-4" disabled={disabled || busy || !!pending}>
        <CodingSettingsFields prefix="new-coding" draft={draft} onChange={setDraft} />
        <Button type="submit" disabled={draft.languages?.length === 0}>Create unpublished problem</Button>
      </fieldset>
      <Button type="button" variant="ghost" onClick={onClose}>Close coding problem form</Button>
    </form>
  </>;
}
