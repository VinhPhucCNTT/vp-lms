import { useCallback, useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { z } from "zod";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription, AlertDialogFooter,
  AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { ApiError, getBaseUrl, getToken } from "@/lib/api-client";
import { ErrorState, LoadingState } from "@/shared/components/api-states";
import {
  assignmentCreationSchema, assignmentErrorCode, assignmentManagementApi, assignmentTextSchema,
  type AssignmentCreation, type ManagedAssignment,
} from "../api/assignment-management-api";
import type { LessonText } from "../api/lesson-management-api";
import {
  AssignmentMarkdown, AssignmentSettingsFields, AssignmentTextFields, SavedAssignmentSettings,
  emptyAssignmentDraft, type AssignmentDraft,
} from "./assignment-authoring-fields";

export type AssignmentSelection = { id: string } | null;
const pendingSchema = z.object({ request: assignmentCreationSchema, conflict: z.boolean() });
const draftSchema = z.object({
  title: z.string(), contentMarkdown: z.string(), submissionType: assignmentCreationSchema.shape.submissionType,
  allowedExtensions: z.string(), maxFileSizeKb: z.string(), maxFileCount: z.string(), minTextLength: z.string(),
  maxTextLength: z.string(), openDate: z.string(), closeDate: z.string(),
});
type Pending = z.infer<typeof pendingSchema>;
const storageFallback = new Map<string, Pending | null>();
const newerDrafts = new Map<string, AssignmentDraft | null>();
const uncertainEdits = new Map<string, { id: string; draft: LessonText }>();
const emptyText = { title: "", contentMarkdown: "" };

function loadPending(key: string) {
  if (storageFallback.has(key)) return { pending: storageFallback.get(key) ?? null, stored: false };
  try {
    const raw = sessionStorage.getItem(key);
    return { pending: raw === null ? null : pendingSchema.parse(JSON.parse(raw)), stored: true };
  } catch {
    return { pending: null, stored: false };
  }
}

function loadNewerDraft(key: string) {
  if (newerDrafts.has(key)) return newerDrafts.get(key) ?? null;
  try {
    const raw = sessionStorage.getItem(`${key}:draft`);
    return raw === null ? null : draftSchema.parse(JSON.parse(raw));
  } catch {
    return null;
  }
}

function localDate(value: string | null) {
  if (value === null) return "";
  const date = new Date(value);
  const local = new Date(date.getTime() - date.getTimezoneOffset() * 60_000);
  return local.toISOString().slice(0, 16);
}

function fromRequest(request: AssignmentCreation): AssignmentDraft {
  return {
    title: request.title, contentMarkdown: request.contentMarkdown, submissionType: request.submissionType,
    allowedExtensions: request.allowedExtensions?.join(", ") ?? "", maxFileSizeKb: String(request.maxFileSizeKb ?? 1024),
    maxFileCount: String(request.maxFileCount ?? ""), minTextLength: String(request.minTextLength ?? ""),
    maxTextLength: String(request.maxTextLength ?? ""), openDate: localDate(request.openDate), closeDate: localDate(request.closeDate),
  };
}

function definiteRejection(error: unknown): error is ApiError {
  return error instanceof ApiError && (error.status === 413 || (error.status === 400 &&
    (assignmentErrorCode(error)?.startsWith("assignment.invalid_") || assignmentErrorCode(error) === "antiforgery.invalid")));
}

function toRequest(draft: AssignmentDraft, text: LessonText): AssignmentCreation {
  const files = draft.submissionType !== "Text";
  const acceptsText = draft.submissionType !== "File";
  const number = (value: string) => value === "" ? null : Number(value);
  function utc(value: string) {
    if (value === "") return null;
    const date = new Date(value);
    if (!Number.isFinite(date.getTime()) || localDate(date.toISOString()) !== value)
      throw new Error("Enter a valid opening or closing time in your local timezone.");
    return date.toISOString();
  }
  return assignmentCreationSchema.parse({
    ...text, creationOperationId: crypto.randomUUID(), submissionType: draft.submissionType,
    allowedExtensions: files && draft.allowedExtensions.trim() ? draft.allowedExtensions.split(",").map((ext) => ext.trim()) : null,
    maxFileSizeKb: files ? number(draft.maxFileSizeKb) : null,
    maxFileCount: files ? number(draft.maxFileCount) : null,
    minTextLength: acceptsText ? number(draft.minTextLength) : null,
    maxTextLength: acceptsText ? number(draft.maxTextLength) : null,
    openDate: utc(draft.openDate), closeDate: utc(draft.closeDate),
  });
}

export function ModuleAssignmentAuthoring({
  moduleId, courseId, accountId, token, disabled, parentsPublished, selection, createOpen, onCloseCreate, onOpenCreated,
  onSelect, onBusy, onSaved, onRecoveryChange,
}: {
  moduleId: string; courseId: string; accountId: string; token: string; disabled: boolean; parentsPublished: boolean;
  selection: AssignmentSelection; onSelect: (selection: AssignmentSelection) => void;
  createOpen: boolean; onCloseCreate: () => void; onOpenCreated: (id: string) => void;
  onBusy: (busy: boolean) => void; onSaved: (created: boolean) => void;
  onRecoveryChange: (needsAttention: boolean) => void;
}) {
  const key = `vp-lms.assignment-creation:${JSON.stringify([getBaseUrl(), accountId, courseId, moduleId])}`;
  const [initial] = useState(() => loadPending(key));
  const [pending, setPending] = useState(initial.pending);
  const [stored, setStored] = useState(initial.stored);
  const [retryAllowed, setRetryAllowed] = useState(false);
  const [initialNewerDraft] = useState(() => loadNewerDraft(key));
  const [draft, setDraft] = useState(() => initialNewerDraft ??
    (initial.pending ? fromRequest(initial.pending.request) : emptyAssignmentDraft));
  const [draftStored, setDraftStored] = useState(true);
  const [edit, setEdit] = useState(() => uncertainEdits.get(key)?.draft ?? emptyText);
  const [unconfirmedId, setUnconfirmedId] = useState(() => uncertainEdits.get(key)?.id ?? null);
  const [saved, setSaved] = useState<ManagedAssignment | null>(null);
  const [detailError, setDetailError] = useState("");
  const [loadAttempt, setLoadAttempt] = useState(0);
  const [review, setReview] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const activeRef = useRef(false);
  const inFlight = useRef(false);
  const hasNewerDraft = useRef(initialNewerDraft !== null);
  const active = useCallback(() => activeRef.current && getToken() === token, [token]);
  const selectedId = selection?.id ?? null;
  const assignment = saved?.id === selectedId ? saved : null;
  const unavailable = disabled || busy;
  const writesBlocked = unavailable || unconfirmedId !== null;

  useLayoutEffect(() => {
    onRecoveryChange(!!pending || unconfirmedId !== null);
  }, [pending, unconfirmedId, onRecoveryChange]);

  useLayoutEffect(() => {
    activeRef.current = true;
    return () => { activeRef.current = false; };
  }, []);

  useLayoutEffect(() => {
    setSaved(null);
    setDetailError("");
    setReview(false);
    if (!selectedId) return;
    const request = new AbortController();
    void assignmentManagementApi.detail(moduleId, selectedId, request.signal).then((result) => {
      if (!active() || request.signal.aborted) return;
      setSaved(result);
      const uncertain = uncertainEdits.get(key);
      setEdit(uncertain?.id === selectedId ? uncertain.draft : result);
    }).catch((failure: unknown) => {
      if (active() && !request.signal.aborted)
        setDetailError(failure instanceof ApiError ? failure.message : "Could not load the assignment.");
    });
    return () => request.abort();
  }, [active, key, loadAttempt, moduleId, selectedId]);

  function remember(operation: Pending | null) {
    setPending(operation);
    try {
      if (operation) sessionStorage.setItem(key, JSON.stringify(operation));
      else sessionStorage.removeItem(key);
      storageFallback.delete(key);
      setStored(true);
    } catch {
      storageFallback.set(key, operation);
      setStored(false);
    }
  }

  function rememberDraft(next: AssignmentDraft | null) {
    hasNewerDraft.current = next !== null;
    try {
      if (next) sessionStorage.setItem(`${key}:draft`, JSON.stringify(next));
      else sessionStorage.removeItem(`${key}:draft`);
      newerDrafts.delete(key);
      setDraftStored(true);
    } catch {
      newerDrafts.set(key, next);
      setDraftStored(false);
    }
  }

  function changeDraft(next: AssignmentDraft) {
    setDraft(next);
    if (pending || hasNewerDraft.current) rememberDraft(next);
  }

  async function run(action: () => Promise<void>) {
    if (!active() || inFlight.current || disabled) return;
    inFlight.current = true;
    onBusy(true);
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await action();
    } finally {
      inFlight.current = false;
      if (active()) {
        setBusy(false);
        onBusy(false);
      }
    }
  }

  function confirmCreation(result: ManagedAssignment) {
    remember(null);
    setRetryAllowed(false);
    if (!hasNewerDraft.current) {
      setDraft(emptyAssignmentDraft);
      if (createOpen) {
        onCloseCreate();
        onOpenCreated(result.id);
      }
    }
    setNotice(`Saved assignment: ${result.title}.`);
    onSaved(true);
  }

  async function send(operation: Pending, retry = false) {
    setRetryAllowed(false);
    try {
      const result = await assignmentManagementApi.create(moduleId, operation.request);
      if (active()) confirmCreation(result);
    } catch (failure) {
      if (!active()) return;
      if (failure instanceof ApiError && failure.status === 409) {
        remember({ ...operation, conflict: true });
        setError(failure.message);
      } else if (definiteRejection(failure)) {
        // An earlier attempt may have committed. Preserve the receipt until explicitly cleared.
        remember(retry ? { ...operation, conflict: true } : null);
        setError(failure.message);
      } else {
        setError("Creation is unconfirmed. Check creation before retrying.");
      }
    }
  }

  function create(event: FormEvent) {
    event.preventDefault();
    if (writesBlocked || pending) return;
    const parsed = assignmentTextSchema.safeParse(draft);
    if (!parsed.success) {
      setError(parsed.error.issues[0].message);
      return;
    }
    if (typeof crypto.randomUUID !== "function") {
      setError("Open the site on localhost or HTTPS to generate a creation UUID.");
      return;
    }
    let request: AssignmentCreation;
    try {
      request = toRequest(draft, parsed.data);
    } catch (failure) {
      setError(failure instanceof z.ZodError ? "Check the submission settings." :
        failure instanceof Error ? failure.message : "Check the submission settings.");
      return;
    }
    void run(async () => {
      rememberDraft(null);
      const operation = { request, conflict: false };
      remember(operation);
      await send(operation);
    });
  }

  function checkCreation(operation: Pending) {
    void run(async () => {
      setRetryAllowed(false);
      try {
        const result = await assignmentManagementApi.recover(moduleId, operation.request.creationOperationId);
        if (!active()) return;
        if (operation.conflict) {
          setNotice("Review the activity list before clearing this conflict.");
        } else if (result) {
          confirmCreation(result);
        } else {
          setNotice("No assignment was found for this operation. The original request may still finish.");
          setRetryAllowed(true);
        }
      } catch (failure) {
        if (!active()) return;
        if (failure instanceof ApiError && failure.status === 409) {
          remember({ ...operation, conflict: true });
          setError(failure.message);
        } else {
          setError("Could not check creation. The original request is still pending.");
        }
      }
    });
  }

  function change(operation: () => Promise<ManagedAssignment>, submitted?: LessonText) {
    if (writesBlocked || !selectedId) return;
    void run(async () => {
      uncertainEdits.set(key, { id: selectedId, draft: edit });
      try {
        const result = await operation();
        if (!active()) return;
        uncertainEdits.delete(key);
        setSaved(result);
        setReview(false);
        if (submitted)
          setEdit((current) => current.title === submitted.title && current.contentMarkdown === submitted.contentMarkdown ? result : current);
        setNotice(submitted ? "Assignment details saved." : result.isPublished ? "Assignment published." : "Assignment unpublished.");
        onSaved(false);
      } catch (failure) {
        if (!active()) return;
        if (definiteRejection(failure)) {
          uncertainEdits.delete(key);
          setError(failure.message);
          return;
        }
        setUnconfirmedId(selectedId);
        setError("The change is unconfirmed. Check the saved assignment before another write.");
      }
    });
  }

  function checkSaved(id: string) {
    void run(async () => {
      try {
        const result = await assignmentManagementApi.detail(moduleId, id);
        if (!active()) return;
        const previousDraft = uncertainEdits.get(key)?.draft;
        uncertainEdits.delete(key);
        setUnconfirmedId(null);
        setSaved(result);
        setDetailError("");
        setReview(true);
        if (previousDraft) setEdit(previousDraft);
        setNotice("Saved state checked. Review it against your draft before trying again.");
        onSaved(false);
      } catch {
        if (active()) setError("Could not check the saved assignment. Your draft is still available.");
      }
    });
  }

  function save(event: FormEvent, id: string) {
    event.preventDefault();
    const parsed = assignmentTextSchema.safeParse(edit);
    if (!parsed.success) {
      setError(parsed.error.issues[0].message);
      return;
    }
    change(() => assignmentManagementApi.edit(moduleId, id, parsed.data), edit);
  }

  return <div className="space-y-3">
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {!stored && <p role="status" className="text-sm text-muted-foreground">
      Session storage is unavailable. Pending assignment creation may be lost if you reload this page.
    </p>}
    {!draftStored && <p role="status" className="text-sm text-muted-foreground">
      The newer assignment draft may be lost if you reload this page.
    </p>}
    {pending && <div className="space-y-2 rounded-md border border-warning/40 bg-warning/10 p-3 text-sm">
      <p className="font-medium">{pending.conflict ? "Conflicting assignment creation" : "Pending assignment creation"} — {pending.request.title}</p>
      <div className="flex flex-wrap gap-2">
        <Button type="button" variant="outline" disabled={unavailable} onClick={() => checkCreation(pending)}>Check creation</Button>
        {retryAllowed && !pending.conflict && <Button type="button" disabled={writesBlocked}
          onClick={() => void run(() => send(pending, true))}>Retry original creation</Button>}
        {pending.conflict && <Button type="button" variant="outline" disabled={unavailable} onClick={() => {
          if (!active() || inFlight.current) return;
          remember(null);
          setError("");
          setNotice("Conflict cleared. Review the activity list before creating another assignment.");
          onSaved(false);
        }}>Clear conflicting request</Button>}
      </div>
    </div>}
    {unconfirmedId && selectedId !== unconfirmedId && <Button type="button" variant="outline" disabled={unavailable}
      onClick={() => onSelect({ id: unconfirmedId })}>Open unconfirmed assignment edit</Button>}
    {selectedId && !assignment && !detailError && <LoadingState label="Loading assignment..." />}
    {detailError && <ErrorState message={detailError} onRetry={unavailable ? undefined : () => setLoadAttempt(loadAttempt + 1)} />}
    {unconfirmedId && selectedId === unconfirmedId && <Button type="button" variant="outline" disabled={unavailable}
      onClick={() => checkSaved(unconfirmedId)}>Check saved assignment</Button>}
    {assignment && <form aria-label="Edit assignment" className="max-w-3xl space-y-4 border-t pt-4"
      onSubmit={(event) => save(event, assignment.id)}>
      <div className="flex flex-wrap items-center gap-2">
        <h5 className="font-semibold">Edit {assignment.title}</h5>
        <Badge variant={assignment.isPublished ? "success" : "outline"}>{assignment.isPublished ? "Published" : "Unpublished"}</Badge>
      </div>
      {!parentsPublished && <p className="text-sm text-muted-foreground">
        Students cannot access this assignment until its course and module are published.
      </p>}
      {review && <details className="space-y-2 text-sm">
        <summary>View saved title and Markdown preview</summary>
        <p className="font-medium">{assignment.title}</p>
        <AssignmentMarkdown markdown={assignment.contentMarkdown} />
      </details>}
      <AssignmentTextFields prefix="edit-assignment" value={edit} onChange={(next) => {
        setEdit(next);
        if (uncertainEdits.get(key)?.id === assignment.id)
          uncertainEdits.set(key, { id: assignment.id, draft: next });
      }} />
      <SavedAssignmentSettings assignment={assignment} />
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={writesBlocked}>Save assignment details</Button>
        {assignment.isPublished ? <AlertDialog>
          <AlertDialogTrigger asChild>
            <Button type="button" variant="outline" disabled={writesBlocked}>Unpublish assignment</Button>
          </AlertDialogTrigger>
          <AlertDialogContent>
            <AlertDialogHeader>
              <AlertDialogTitle>Unpublish this assignment?</AlertDialogTitle>
              <AlertDialogDescription>Students lose access until it is published again. Saved submissions, attachments,
                and grades are preserved. You can still review and grade finalized work.</AlertDialogDescription>
            </AlertDialogHeader>
            <AlertDialogFooter>
              <AlertDialogCancel>Cancel</AlertDialogCancel>
              <AlertDialogAction variant="destructive" disabled={writesBlocked}
                onClick={() => change(() => assignmentManagementApi.publish(moduleId, assignment.id, false))}>
                Unpublish assignment
              </AlertDialogAction>
            </AlertDialogFooter>
          </AlertDialogContent>
        </AlertDialog> : <Button type="button" variant="outline" disabled={writesBlocked}
          onClick={() => change(() => assignmentManagementApi.publish(moduleId, assignment.id, true))}>Publish assignment</Button>}
        <Button type="button" variant="ghost" disabled={unavailable} onClick={() => onSelect(null)}>Close assignment editor</Button>
      </div>
    </form>}
    <form id="new-assignment-form" aria-label="Create assignment" hidden={!createOpen}
      className="max-w-3xl space-y-4 border-t pt-4" onSubmit={create}>
      <h5 className="font-semibold">New assignment</h5>
      <AssignmentTextFields prefix="new-assignment" value={draft} onChange={changeDraft} />
      <AssignmentSettingsFields value={draft} onChange={changeDraft} />
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={writesBlocked || pending !== null}>Create unpublished assignment</Button>
        <Button type="button" variant="ghost" disabled={unavailable} onClick={onCloseCreate}>Close assignment form</Button>
      </div>
    </form>
  </div>;
}
