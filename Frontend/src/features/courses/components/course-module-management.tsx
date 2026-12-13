import { useCallback, useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { z } from "zod";
import { useSearchParams } from "react-router-dom";
import { PlusIcon } from "lucide-react";
import { AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription, AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger } from "@/components/ui/alert-dialog";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, getBaseUrl, getToken } from "@/lib/api-client";
import { ErrorState, LoadingState } from "@/shared/components/api-states";
import { ModuleLessonManagement } from "./module-lesson-management";
import {
  moduleCreationSchema, moduleManagementApi, moduleMetadataSchema,
  type ManagedModule, type ManagedModulePage, type ModuleMetadata,
} from "../api/module-management-api";

const pageSize = 10;
function returnPage(value: string | null) {
  const page = Number(value);
  return Number.isSafeInteger(page) && page >= 1 && page <= 214748364 ? page : 1;
}
const emptyDraft = { title: "", description: "" };
const pendingSchema = z.object({ request: moduleCreationSchema, conflict: z.boolean() });
type PendingCreation = z.infer<typeof pendingSchema>;
type Edit = { id: string; draft: ModuleMetadata };

// Keep the pending request during in-app navigation even when session storage is blocked.
const memory = new Map<string, PendingCreation | null>();

function readPending(key: string) {
  if (memory.has(key)) return { operation: memory.get(key) ?? null, stored: false };
  try {
    const raw = sessionStorage.getItem(key);
    return { operation: raw === null ? null : pendingSchema.parse(JSON.parse(raw)), stored: true };
  } catch {
    return { operation: null, stored: false };
  }
}

function errorCode(error: ApiError) {
  return (error.body as { code?: string } | null)?.code;
}

export function CourseModuleManagement({ courseId, accountId, token, courseBusy, coursePublished, onRecoveryChange }: {
  courseId: string; accountId: string; token: string; courseBusy: boolean; coursePublished: boolean;
  onRecoveryChange: (needsAttention: boolean) => void;
}) {
  const [returnContext] = useSearchParams();
  const returnModule = returnContext.get("module");
  const storageKey = `vp-lms.module-creation:${JSON.stringify([getBaseUrl(), accountId, courseId])}`;
  const [initial] = useState(() => readPending(storageKey));
  const [pending, setPending] = useState(initial.operation);
  const [stored, setStored] = useState(initial.stored);
  const [draft, setDraft] = useState<ModuleMetadata>(initial.operation?.request ?? emptyDraft);
  const [createOpen, setCreateOpen] = useState(false);
  const [canRetry, setCanRetry] = useState(false);
  const [edit, setEdit] = useState<Edit | null>(null);
  const [activitiesModuleId, setActivitiesModuleId] = useState(returnModule);
  const [activitiesOpen, setActivitiesOpen] = useState(returnModule !== null);
  const [activityNeedsAttention, setActivityNeedsAttention] = useState(false);
  const [unconfirmedId, setUnconfirmedId] = useState<string | null>(null);
  const [page, setPage] = useState(() => returnModule ? returnPage(returnContext.get("modulePage")) : 1);
  const [result, setResult] = useState<ManagedModulePage | null>(null);
  const [loading, setLoading] = useState(true);
  const [readError, setReadError] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const inFlight = useRef(false);
  const mounted = useRef(false);
  const listRead = useRef<AbortController | null>(null);
  const active = useCallback(() => mounted.current && getToken() === token, [token]);

  useLayoutEffect(() => {
    onRecoveryChange(!!pending || !!unconfirmedId || activityNeedsAttention);
  }, [pending, unconfirmedId, activityNeedsAttention, onRecoveryChange]);

  const refresh = useCallback(async () => {
    if (!active()) return null;
    listRead.current?.abort();
    const request = new AbortController();
    listRead.current = request;
    setReadError("");
    setLoading(true);
    try {
      const saved = await moduleManagementApi.list(courseId, page, pageSize, request.signal);
      if (!active() || request.signal.aborted) return null;
      setResult(saved);
      return saved;
    } catch (failure) {
      if (active() && !request.signal.aborted) {
        setReadError(failure instanceof ApiError ? failure.message : "Could not load modules.");
      }
      return null;
    } finally {
      if (active() && !request.signal.aborted) setLoading(false);
    }
  }, [active, courseId, page]);

  useLayoutEffect(() => {
    mounted.current = true;
    void refresh();
    return () => {
      mounted.current = false;
      listRead.current?.abort();
    };
  }, [refresh]);

  function remember(operation: PendingCreation | null) {
    setPending(operation);
    try {
      if (operation) sessionStorage.setItem(storageKey, JSON.stringify(operation));
      else sessionStorage.removeItem(storageKey);
      memory.delete(storageKey);
      setStored(true);
    } catch {
      memory.set(storageKey, operation);
      setStored(false);
    }
  }

  async function run(action: () => Promise<void>) {
    if (!active() || inFlight.current || courseBusy) return;
    inFlight.current = true;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await action();
    } finally {
      inFlight.current = false;
      if (active()) setBusy(false);
    }
  }

  async function confirmCreation(operation: PendingCreation, saved: ManagedModule) {
    remember(null);
    setCanRetry(false);
    setDraft((current) => current.title === operation.request.title && current.description === operation.request.description
      ? emptyDraft : current);
    setNotice(`Saved module: ${saved.title}.`);
    await refresh();
  }

  async function sendCreation(operation: PendingCreation, retry: boolean) {
    setCanRetry(false);
    try {
      const saved = await moduleManagementApi.create(courseId, operation.request);
      if (active()) await confirmCreation(operation, saved);
    } catch (failure) {
      if (!active()) return;
      if (failure instanceof ApiError && failure.status === 409) {
        remember({ ...operation, conflict: true });
        setError(failure.message);
      } else if (!retry && failure instanceof ApiError && failure.status === 400 &&
        ["module.invalid_title", "module.invalid_description", "module.invalid_creation_operation"].includes(errorCode(failure) ?? "")) {
        remember(null);
        setError(failure.message);
      } else {
        setError("Creation is unconfirmed. Check the saved module before retrying.");
      }
    }
  }

  function create(event: FormEvent) {
    event.preventDefault();
    if (pending || writeDisabled) return;
    const parsed = moduleMetadataSchema.safeParse(draft);
    if (!parsed.success) {
      setError(parsed.error.issues[0].message);
      return;
    }
    void run(async () => {
      if (typeof crypto.randomUUID !== "function") {
        setError("This browser context cannot generate a creation UUID. Open the site on localhost or HTTPS.");
        return;
      }
      const operation = { request: { ...parsed.data, creationOperationId: crypto.randomUUID() }, conflict: false };
      setDraft(parsed.data);
      remember(operation);
      await sendCreation(operation, false);
    });
  }

  function checkCreation(operation: PendingCreation) {
    void run(async () => {
      setCanRetry(false);
      try {
        const saved = await moduleManagementApi.list(courseId, 1, 1, undefined, operation.request.creationOperationId);
        if (!active()) return;
        if (saved.data[0] && !operation.conflict) {
          await confirmCreation(operation, saved.data[0]);
        } else if (operation.conflict) {
          setNotice("The saved result could not confirm this conflicting request.");
        } else {
          setNotice("No matching module was visible yet. The original request may still finish.");
          setCanRetry(true);
        }
      } catch {
        if (active()) setError("Could not check creation. The original request is still pending.");
      }
    });
  }

  function mutate(moduleId: string, operation: () => Promise<ManagedModule>, message: string, closeEdit = false) {
    if (writeDisabled) return;
    void run(async () => {
      try {
        await operation();
        if (!active()) return;
        if (closeEdit) setEdit(null);
        setNotice(message);
        await refresh();
      } catch (failure) {
        if (!active()) return;
        if (failure instanceof ApiError && failure.status === 400 &&
          ["module.invalid_title", "module.invalid_description"].includes(errorCode(failure) ?? "")) {
          setError(failure.message);
          return;
        }
        setUnconfirmedId(moduleId);
        setError("The change is unconfirmed. Check the saved module before another write.");
      }
    });
  }

  function saveEdit(event: FormEvent, current: Edit) {
    event.preventDefault();
    const parsed = moduleMetadataSchema.safeParse(current.draft);
    if (!parsed.success) {
      setError(parsed.error.issues[0].message);
      return;
    }
    mutate(current.id, () => moduleManagementApi.edit(current.id, parsed.data), "Module details saved.", true);
  }

  const writeDisabled = courseBusy || busy || loading || !!readError || !!unconfirmedId;
  const pageDisabled = busy || loading || !!unconfirmedId || edit !== null;
  const rows = result?.pageNumber === page ? result.data : [];
  const pages = Math.max(1, Math.ceil((result?.maxCount ?? 0) / pageSize));

  return <section className="space-y-4" aria-labelledby="course-modules-heading">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <h2 id="course-modules-heading" className="text-lg font-semibold">Modules</h2>
      <Button type="button" variant="outline" aria-expanded={createOpen} aria-controls="new-module-form"
        onClick={() => setCreateOpen(!createOpen)}>
        {createOpen ? "Hide module form" : <><PlusIcon aria-hidden="true" /> Add module</>}
      </Button>
    </div>
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {!stored && <p role="status" className="text-sm text-muted-foreground">
      Session storage is unavailable. A pending request in this page may be lost on reload.
    </p>}
    {pending && <div className="space-y-2 rounded-md border border-warning/40 bg-warning/10 p-3 text-sm">
      <p className="font-medium">{pending.conflict ? "Conflicting module creation" : "Pending module creation"} — {pending.request.title}</p>
      <div className="flex flex-wrap gap-2">
        <Button type="button" variant="outline" disabled={busy || courseBusy} onClick={() => checkCreation(pending)}>Check creation</Button>
        {canRetry && !pending.conflict && <Button type="button" disabled={writeDisabled}
          onClick={() => void run(() => sendCreation(pending, true))}>Retry original creation</Button>}
        {pending.conflict && <Button type="button" variant="outline" disabled={busy} onClick={() => {
          if (!active() || inFlight.current) return;
          remember(null);
          setError("");
          setNotice("Conflicting request cleared. Review the module list before creating another module.");
        }}>Clear conflicting request</Button>}
      </div>
    </div>}
    <form id="new-module-form" onSubmit={create} hidden={!createOpen}
      className="max-w-3xl space-y-3 border-t pt-4" aria-label="Create module">
      <h3 className="font-semibold">New module</h3>
      <ModuleFields prefix="new-module" value={draft} onChange={setDraft} disabled={busy} />
      <Button type="submit" disabled={writeDisabled || pending !== null}>Create module</Button>
    </form>
    {unconfirmedId && <Button variant="outline" disabled={busy || courseBusy} onClick={() => void run(async () => {
      const saved = await refresh();
      if (!active()) return;
      if (saved?.data.some((row) => row.id === unconfirmedId)) {
        setUnconfirmedId(null);
        setNotice("Stored module checked. Review its saved values before trying again.");
      } else {
        setError("Could not confirm the stored module. Your changes are still in the form.");
      }
    })}>Check saved module</Button>}
    {loading && <LoadingState label="Loading modules..." />}
    {readError && <ErrorState message={readError} onRetry={busy ? undefined : refresh} />}
    {!loading && !readError && result?.maxCount === 0 && <p className="text-sm text-muted-foreground">No modules have been added yet.</p>}
    {rows.length > 0 && <ul className="divide-y border-y">
      {rows.map((module) => <li key={module.id} className="space-y-3 py-3">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div className="min-w-0 space-y-1">
            <div className="flex flex-wrap items-center gap-2">
              <h3 className="break-words text-base font-semibold">{module.title}</h3>
              <Badge variant={module.isPublished ? "success" : "outline"}>{module.isPublished ? "Published" : "Unpublished"}</Badge>
            </div>
            <p className="text-sm text-muted-foreground">
              <span className="font-medium text-foreground">{module.activityCount === 0 ? "No activities" :
                `${module.activityCount} ${module.activityCount === 1 ? "activity" : "activities"}`}</span> · Order {module.orderIndex}
            </p>
            {module.description && <p className="line-clamp-2 whitespace-pre-wrap break-words text-sm">{module.description}</p>}
          </div>
          <div className="flex flex-wrap gap-2">
            <Button type="button" variant="outline" aria-expanded={activitiesModuleId === module.id && activitiesOpen}
              onClick={() => {
                if (activitiesModuleId === module.id) {
                  setActivitiesOpen(!activitiesOpen);
                } else {
                  setActivityNeedsAttention(false);
                  setActivitiesModuleId(module.id);
                  setActivitiesOpen(true);
                }
              }}>
              {activitiesModuleId === module.id && activitiesOpen ? "Close activities" :
                activitiesModuleId === module.id && activityNeedsAttention ? "Review activity changes" : "Activities"}
            </Button>
            <Button type="button" variant="outline" disabled={writeDisabled || edit !== null}
              onClick={() => setEdit({ id: module.id, draft: { title: module.title, description: module.description ?? "" } })}>Edit</Button>
            {module.isPublished ? <UnpublishModule disabled={writeDisabled} onConfirm={() =>
              mutate(module.id, () => moduleManagementApi.setPublication(module.id, false), "Module unpublished.")} /> :
              <Button type="button" variant="outline" disabled={writeDisabled} onClick={() =>
                mutate(module.id, () => moduleManagementApi.setPublication(module.id, true), "Module published.")}>Publish</Button>}
          </div>
        </div>
        {edit?.id === module.id && <form className="space-y-3 border-t pt-4" onSubmit={(event) => saveEdit(event, edit)} aria-label="Edit module">
          <ModuleFields prefix="edit-module" value={edit.draft} disabled={busy}
            onChange={(next) => setEdit({ id: module.id, draft: next })} />
          <div className="flex gap-2">
            <Button type="submit" disabled={writeDisabled}>Save module details</Button>
            <Button type="button" variant="outline" disabled={busy || !!unconfirmedId} onClick={() => setEdit(null)}>Cancel</Button>
          </div>
        </form>}
        {activitiesModuleId === module.id && <div hidden={!activitiesOpen}>
          <ModuleLessonManagement key={module.id}
            courseId={courseId} moduleId={module.id} moduleTitle={module.title} accountId={accountId} token={token}
            modulePage={page} initialActivityPage={returnModule === module.id ? returnPage(returnContext.get("activityPage")) : 1}
            parentBusy={writeDisabled} parentsPublished={coursePublished && module.isPublished}
            onCreationConfirmed={refresh} onRecoveryChange={setActivityNeedsAttention} />
        </div>}
      </li>)}
    </ul>}
    {pages > 1 && <nav className="flex flex-wrap items-center gap-3" aria-label="Module pages">
      <Button variant="outline" disabled={pageDisabled || page === 1} onClick={() => {
        setActivitiesModuleId(null);
        setActivityNeedsAttention(false);
        setPage(page - 1);
      }}>Previous</Button>
      <span className="text-sm">Page {page} of {pages}</span>
      <Button variant="outline" disabled={pageDisabled || page >= pages} onClick={() => {
        setActivitiesModuleId(null);
        setActivityNeedsAttention(false);
        setPage(page + 1);
      }}>Next</Button>
    </nav>}
  </section>;
}

function ModuleFields({ prefix, value, onChange, disabled }: {
  prefix: string; value: ModuleMetadata; onChange: (value: ModuleMetadata) => void; disabled: boolean;
}) {
  return <>
    <div className="space-y-2">
      <Label htmlFor={`${prefix}-title`}>Module title</Label>
      <Input id={`${prefix}-title`} value={value.title} maxLength={200} required disabled={disabled}
        onChange={(event) => onChange({ ...value, title: event.target.value })} />
    </div>
    <div className="space-y-2">
      <Label htmlFor={`${prefix}-description`}>Description (optional)</Label>
      <Textarea id={`${prefix}-description`} value={value.description} maxLength={10000} disabled={disabled}
        onChange={(event) => onChange({ ...value, description: event.target.value })} />
    </div>
  </>;
}

function UnpublishModule({ disabled, onConfirm }: { disabled: boolean; onConfirm: () => void }) {
  return <AlertDialog>
    <AlertDialogTrigger asChild><Button type="button" variant="outline" disabled={disabled}>Unpublish</Button></AlertDialogTrigger>
    <AlertDialogContent>
      <AlertDialogHeader>
        <AlertDialogTitle>Unpublish this module?</AlertDialogTitle>
        <AlertDialogDescription>
          Students will lose access to this module and its activities. Saved work is retained and existing assessment deadlines still apply.
        </AlertDialogDescription>
      </AlertDialogHeader>
      <AlertDialogFooter>
        <AlertDialogCancel>Cancel</AlertDialogCancel>
        <AlertDialogAction variant="destructive" disabled={disabled} onClick={onConfirm}>Unpublish module</AlertDialogAction>
      </AlertDialogFooter>
    </AlertDialogContent>
  </AlertDialog>;
}
