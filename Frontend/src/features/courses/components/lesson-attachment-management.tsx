import { useLayoutEffect, useRef, useState, useSyncExternalStore } from "react";
import { z } from "zod";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import type { LessonAttachment } from "@/features/activity/lesson-attachments-api";
import { ApiError, getBaseUrl } from "@/lib/api-client";
import { getApiSession, subscribeApiSession } from "@/lib/api-session";
import { lessonManagementApi } from "../api/lesson-management-api";
import { LessonAttachmentList } from "./lesson-attachment-list";

const extensions = [".pdf", ".docx", ".txt", ".md", ".xlsx", ".csv", ".pptx", ".png", ".jpg", ".jpeg", ".py", ".c", ".cpp", ".h", ".hpp"];
const pendingSchema = z.discriminatedUnion("type", [
  z.object({ type: z.literal("upload"), id: z.string().uuid(), conflict: z.boolean() }),
  z.object({ type: z.literal("remove"), id: z.string().min(1) }),
]);
type Pending = z.infer<typeof pendingSchema>;
const memory = new Map<string, Pending | null>();
const retainedFiles = new Map<string, File>();

function readPending(key: string) {
  if (memory.has(key)) return { pending: memory.get(key) ?? null, persistent: false };
  try {
    const value = sessionStorage.getItem(key);
    return { pending: value === null ? null : pendingSchema.parse(JSON.parse(value)), persistent: true };
  } catch {
    return { pending: null, persistent: false };
  }
}

function errorCode(failure: unknown) {
  return failure instanceof ApiError ? (failure.body as { code?: string } | null)?.code : undefined;
}

function validate(file: File) {
  if (file.size === 0 || file.size > 10 * 1024 ** 2) return "Choose a nonempty file up to 10 MiB.";
  if (file.name.length > 200 || /^[\s.]|[\s.]$|[<>:"/\\|?*\p{Cc}\p{Cf}]/u.test(file.name)) {
    return "Choose a safe filename of at most 200 characters.";
  }
  if (!extensions.some((extension) => file.name.toLowerCase().endsWith(extension))) return "Choose an accepted file type.";
  return "";
}

export function LessonAttachmentManagement({ activityId, token }: {
  activityId: string;
  token: string;
}) {
  const sessionId = useSyncExternalStore(subscribeApiSession, () => {
    const session = getApiSession();
    return session?.token === token ? session.id : undefined;
  });
  const storageKey = `vp-lms.lesson-attachment:${JSON.stringify([getBaseUrl(), getApiSession()?.user.id, activityId])}`;
  return sessionId ? <AttachmentPanel key={JSON.stringify([sessionId, storageKey])}
    activityId={activityId} sessionId={sessionId} storageKey={storageKey} /> : null;
}

type Request = { expectedSessionId: string; signal: AbortSignal };

function AttachmentPanel({ activityId, sessionId, storageKey }: { activityId: string; sessionId: string; storageKey: string }) {
  const [initial] = useState(() => readPending(storageKey));
  const [pending, setPending] = useState(initial.pending);
  const [persistent, setPersistent] = useState(initial.persistent);
  const [selected, setSelected] = useState(() => retainedFiles.get(storageKey));
  const [inputVersion, setInputVersion] = useState(0);
  const [list, setList] = useState<LessonAttachment[]>();
  const [busy, setBusy] = useState(false);
  const [retry, setRetry] = useState(false);
  const [confirm, setConfirm] = useState<LessonAttachment>();
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const inFlight = useRef<AbortController | null>(null);

  function remember(next: Pending | null) {
    setPending(next);
    try {
      if (next) sessionStorage.setItem(storageKey, JSON.stringify(next));
      else sessionStorage.removeItem(storageKey);
      memory.delete(storageKey);
      setPersistent(true);
    } catch {
      memory.set(storageKey, next);
      setPersistent(false);
    }
  }

  function finish() {
    remember(null);
    retainedFiles.delete(storageKey);
    setSelected(undefined);
    setInputVersion((value) => value + 1);
    setRetry(false);
  }

  async function run(action: (request: Request, active: () => boolean) => Promise<void>) {
    if (inFlight.current || getApiSession()?.id !== sessionId) return;
    const controller = new AbortController();
    inFlight.current = controller;
    const active = () => !controller.signal.aborted && getApiSession()?.id === sessionId;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await action({ expectedSessionId: sessionId, signal: controller.signal }, active);
    } catch (failure) {
      if (active()) setError(failure instanceof ApiError ? failure.message : "Could not read saved attachments. Try again.");
    } finally {
      if (inFlight.current === controller) inFlight.current = null;
      if (active()) setBusy(false);
    }
  }

  async function readList(request: Request, active: () => boolean) {
    const saved = await lessonManagementApi.attachments(activityId, request);
    if (active()) setList(saved);
    return saved;
  }

  useLayoutEffect(() => {
    void run(async (request, active) => {
      await readList(request, active);
    });
    return () => {
      inFlight.current?.abort();
      inFlight.current = null;
    };
    // The panel is keyed by lesson, API target, and session.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  function refresh() {
    void run(async (request, active) => {
      const saved = await readList(request, active);
      if (!active() || pending?.type !== "remove") return;
      if (saved.every((file) => file.id !== pending.id)) {
        finish();
        setNotice("The attachment is no longer in the saved list.");
      } else {
        setNotice("The attachment is still listed. You can repeat removal for this file.");
      }
    });
  }

  function upload(operation?: Extract<Pending, { type: "upload" }>) {
    if (!selected || (pending && !operation)) return;
    const file = selected;
    const invalid = validate(file);
    if (invalid) return setError(invalid);
    if (!operation && typeof crypto.randomUUID !== "function") {
      return setError("Open the site on localhost or HTTPS to start an upload.");
    }
    void run(async (request, active) => {
      const current = operation ?? { type: "upload", id: crypto.randomUUID(), conflict: false };
      retainedFiles.set(storageKey, file);
      remember(current);
      setRetry(false);
      try {
        await lessonManagementApi.uploadAttachment(activityId, current.id, file, request);
      } catch (failure) {
        if (!active()) return;
        const code = errorCode(failure);
        if (code === "lesson.attachment_operation_conflict") {
          remember({ ...current, conflict: true });
          setError("This UUID is reserved for a different or removed upload. Check its saved state before clearing it.");
        } else if (!operation && (failure instanceof ApiError && failure.status === 413 ||
          ["lesson.attachment_limit", "lesson.attachment_filename", "lesson.attachment_extension",
            "lesson.attachment_size", "lesson.attachment_count"].includes(code ?? ""))) {
          finish();
          setError(failure instanceof ApiError && failure.status !== 413 ? failure.message : "The upload request is too large.");
        } else {
          setError("Upload is unconfirmed. Check the upload before retrying.");
        }
        return;
      }
      if (!active()) return;
      finish();
      setNotice("Attachment saved.");
      await readList(request, active);
    });
  }

  function checkUpload(operation: Extract<Pending, { type: "upload" }>) {
    void run(async (request, active) => {
      setRetry(false);
      const result = await lessonManagementApi.recoverAttachment(activityId, operation.id, request);
      if (!active()) return;
      if (result.state === "absent") {
        setNotice("No saved upload was found yet. The original request may still finish.");
        setRetry(!operation.conflict);
      } else if (result.state === "removed" || !operation.conflict) {
        finish();
        setNotice(result.state === "saved" ? "Saved attachment confirmed." : "This upload was saved and later removed.");
        await readList(request, active);
      } else {
        setNotice("This UUID has a saved attachment. Review the saved list, then clear the conflicting upload when ready.");
        await readList(request, active);
      }
    });
  }

  function remove(id: string) {
    void run(async (request, active) => {
      setConfirm(undefined);
      remember({ type: "remove", id });
      try {
        await lessonManagementApi.removeAttachment(activityId, id, request);
      } catch {
        if (active()) setError("Removal is unconfirmed. Refresh the saved list or retry removal for the same file.");
        return;
      }
      if (!active()) return;
      finish();
      setNotice("Attachment removed.");
      await readList(request, active);
    });
  }

  return <section className="max-w-3xl space-y-3 border-t pt-4" aria-label="Manage lesson attachments">
    <h5 className="font-semibold">Attachments {list && `(${list.length}/5)`}</h5>
    <p className="text-sm text-muted-foreground">Up to five files, 10 MiB each. Accepted types {extensions.join(", ")}.</p>
    {list === undefined && busy && <p role="status" className="text-sm">Loading saved attachments…</p>}
    {list?.length === 0 && <p className="text-sm text-muted-foreground">No saved attachments.</p>}
    {list && <LessonAttachmentList activityId={activityId} sessionId={sessionId} attachments={list} actions={(file) =>
      <Button type="button" variant="outline" size="sm" disabled={busy || !!pending} onClick={() => setConfirm(file)}
        aria-label={`Remove ${file.originalFileName}`}>Remove</Button>} />}
    {confirm && <div role="group" aria-label="Confirm attachment removal" className="space-y-2">
      <p className="break-all text-sm">Remove {confirm.originalFileName} from this lesson?</p>
      <div className="flex gap-2">
        <Button type="button" size="sm" variant="destructive" disabled={busy} onClick={() => remove(confirm.id)}>Confirm removal</Button>
        <Button type="button" size="sm" variant="outline" onClick={() => setConfirm(undefined)}>Cancel</Button>
      </div>
    </div>}
    {pending?.type !== "remove" && !pending?.conflict && <div className="space-y-2">
      <Label htmlFor="lesson-attachment-file">Choose an attachment</Label>
      <Input key={inputVersion} type="file" id="lesson-attachment-file" accept={extensions.join(",")} disabled={busy}
        onChange={(event) => setSelected(event.target.files?.[0])} />
      {selected && <p className="break-all text-sm text-muted-foreground">{selected.name}</p>}
    </div>}
    {pending?.type === "upload" && <p className="text-sm">Check this upload before trying again. After reload you may need to reselect the original file.</p>}
    {pending?.type === "remove" && <p className="text-sm">Check the saved list or repeat removal to resolve the pending request.</p>}
    {pending && !persistent && <p className="text-sm" role="status">This browser could not store the pending request. It may be lost on reload.</p>}
    <div className="flex flex-wrap gap-2">
      {!pending && <Button type="button" disabled={busy || !selected || !!confirm} onClick={() => upload()}>Upload file</Button>}
      {pending?.type === "upload" && <>
        <Button type="button" variant="outline" disabled={busy} onClick={() => checkUpload(pending)}>Check upload</Button>
        {retry && <Button type="button" disabled={busy || !selected} onClick={() => upload(pending)}>Retry same upload</Button>}
        {pending.conflict && <Button type="button" variant="outline" disabled={busy} onClick={() => {
          if (window.confirm("Clear this conflicting request? Saved attachments will stay in the list.")) finish();
        }}>Clear conflicting request</Button>}
      </>}
      {pending?.type === "remove" && <Button type="button" variant="outline" disabled={busy}
        onClick={() => remove(pending.id)}>Retry same removal</Button>}
      <Button type="button" variant="ghost" disabled={busy} onClick={refresh}>Refresh attachments</Button>
    </div>
    {busy && list !== undefined && <p role="status" className="text-sm">Checking attachments…</p>}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
  </section>;
}
