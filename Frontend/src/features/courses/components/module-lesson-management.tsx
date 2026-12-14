import { useCallback, useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { z } from "zod";
import { Link } from "react-router-dom";
import { BookOpenIcon, ClipboardCheckIcon, CodeIcon, FileTextIcon, PlayCircleIcon, PlusIcon } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { ActivityType } from "@/features/activity/activity-api";
import { ApiError, getBaseUrl, getToken } from "@/lib/api-client";
import { ErrorState, LoadingState } from "@/shared/components/api-states";
import { MarkdownContent } from "@/shared/components/markdown-content";
import { ModuleAssignmentAuthoring, type AssignmentSelection } from "./module-assignment-authoring";
import { ModuleAssessmentCreation } from "./module-assessment-creation";
import { ModuleCodingCreation } from "./module-coding-creation";
import { LessonAttachmentManagement } from "./lesson-attachment-management";
import { codingEditorPath } from "../api/coding-management-api";
import {
  lessonCreationSchema, lessonManagementApi, lessonTextSchema, maxMarkdownLength,
  type LessonText, type ManagedActivityPage, type ManagedLesson,
} from "../api/lesson-management-api";

const pageSize = 10;
const activityPresentation = {
  [ActivityType.Lesson]: { label: "Lesson", Icon: PlayCircleIcon },
  [ActivityType.Assignment]: { label: "Assignment", Icon: FileTextIcon },
  [ActivityType.Assessment]: { label: "Assessment", Icon: ClipboardCheckIcon },
  [ActivityType.Problem]: { label: "Coding Problem", Icon: CodeIcon },
};
const emptyDraft: LessonText = { title: "", contentMarkdown: "" };
const pendingSchema = z.object({ request: lessonCreationSchema, conflict: z.boolean() });
type PendingCreation = z.infer<typeof pendingSchema>;
const memory = new Map<string, PendingCreation | null>();
const unconfirmedEdits = new Map<string, { activityId: string; draft: LessonText }>();
const maxStoredLength = 640 * 1024;

function readPending(key: string) {
  if (memory.has(key)) return { operation: memory.get(key) ?? null, stored: false };
  try {
    const raw = sessionStorage.getItem(key);
    if (raw !== null && raw.length > maxStoredLength) throw new Error("Pending lesson is too large.");
    return { operation: raw === null ? null : pendingSchema.parse(JSON.parse(raw)), stored: true };
  } catch {
    return { operation: null, stored: false };
  }
}

function errorCode(error: ApiError) {
  return (error.body as { code?: string } | null)?.code;
}

function invalidText(error: unknown) {
  return error instanceof ApiError && error.status === 400 &&
    ["lesson.invalid_title", "lesson.invalid_markdown", "lesson.invalid_creation_operation"].includes(errorCode(error) ?? "");
}

function matchesDraft(first: LessonText, second: LessonText) {
  return first.title === second.title && first.contentMarkdown === second.contentMarkdown;
}

export function ModuleLessonManagement({ courseId, moduleId, moduleTitle, accountId, token, modulePage, initialActivityPage, parentBusy, parentsPublished,
  onCreationConfirmed, onRecoveryChange }: {
  courseId: string;
  moduleId: string;
  moduleTitle: string;
  accountId: string;
  token: string;
  modulePage: number;
  initialActivityPage: number;
  parentBusy: boolean;
  parentsPublished: boolean;
  onCreationConfirmed: () => void;
  onRecoveryChange: (needsAttention: boolean) => void;
}) {
  const storageKey = `vp-lms.lesson-creation:${JSON.stringify([getBaseUrl(), accountId, courseId, moduleId])}`;
  const [initial] = useState(() => readPending(storageKey));
  const [pending, setPending] = useState(initial.operation);
  const [stored, setStored] = useState(initial.stored);
  const [canRetry, setCanRetry] = useState(false);
  const [createDraft, setCreateDraft] = useState<LessonText>(initial.operation?.request ?? emptyDraft);
  const [initialEdit] = useState(() => unconfirmedEdits.get(storageKey));
  const [editDraft, setEditDraft] = useState<LessonText>(initialEdit?.draft ?? emptyDraft);
  const [selectedId, setSelectedId] = useState<string | null>(initialEdit?.activityId ?? null);
  const [lesson, setLesson] = useState<ManagedLesson | null>(null);
  const [unconfirmed, setUnconfirmed] = useState(!!initialEdit);
  const [detailAttempt, setDetailAttempt] = useState(0);
  const [review, setReview] = useState(false);
  const [page, setPage] = useState(initialActivityPage);
  const [result, setResult] = useState<ManagedActivityPage | null>(null);
  const [loading, setLoading] = useState(true);
  const [listError, setListError] = useState("");
  const [detailError, setDetailError] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const [assignmentBusy, setAssignmentBusy] = useState(false);
  const [assignmentNeedsAttention, setAssignmentNeedsAttention] = useState(false);
  const [assessmentBusy, setAssessmentBusy] = useState(false);
  const [assessmentNeedsAttention, setAssessmentNeedsAttention] = useState(false);
  const [codingBusy, setCodingBusy] = useState(false);
  const [codingNeedsAttention, setCodingNeedsAttention] = useState(false);
  const [createForm, setCreateForm] = useState<"lesson" | "assignment" | "assessment" | "coding" | null>(null);
  const [assignmentSelection, setAssignmentSelection] = useState<AssignmentSelection>(null);
  const mounted = useRef(false);
  const inFlight = useRef(false);
  const listRead = useRef<AbortController | null>(null);
  const active = useCallback(() => mounted.current && getToken() === token, [token]);
  const disabled = parentBusy || busy || assignmentBusy || assessmentBusy || codingBusy;
  const writesBlocked = disabled || unconfirmed;

  useLayoutEffect(() => {
    onRecoveryChange(!!pending || unconfirmed || assignmentNeedsAttention || assessmentNeedsAttention || codingNeedsAttention);
  }, [pending, unconfirmed, assignmentNeedsAttention, assessmentNeedsAttention, codingNeedsAttention, onRecoveryChange]);

  useLayoutEffect(() => {
    if (createForm) document.getElementById(`new-${createForm}-title`)?.focus();
  }, [createForm]);

  function selectAssignment(selection: AssignmentSelection) {
    setAssignmentSelection(selection);
    if (selection !== null) setSelectedId(null);
  }

  const refresh = useCallback(async () => {
    if (!active()) return;
    listRead.current?.abort();
    const request = new AbortController();
    listRead.current = request;
    setListError("");
    setLoading(true);
    try {
      const saved = await lessonManagementApi.list(moduleId, page, pageSize, request.signal);
      if (active() && !request.signal.aborted) {
        setResult(saved);
        const lastPage = Math.max(1, Math.ceil(saved.maxCount / pageSize));
        if (page > lastPage) setPage(lastPage);
      }
    } catch (failure) {
      if (active() && !request.signal.aborted) {
        setListError(failure instanceof ApiError ? failure.message : "Could not load activities.");
      }
    } finally {
      if (active() && !request.signal.aborted) setLoading(false);
    }
  }, [active, moduleId, page]);

  useLayoutEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      listRead.current?.abort();
    };
  }, []);

  useLayoutEffect(() => {
    void refresh();
    return () => listRead.current?.abort();
  }, [refresh]);

  useLayoutEffect(() => {
    setLesson(null);
    setDetailError("");
    setReview(false);
    if (selectedId === null) return;

    const request = new AbortController();
    void lessonManagementApi.detail(moduleId, selectedId, request.signal).then((saved) => {
      if (!active() || request.signal.aborted) return;
      setLesson(saved);
      const submittedEdit = unconfirmedEdits.get(storageKey);
      if (submittedEdit?.activityId !== selectedId) {
        setEditDraft({ title: saved.title, contentMarkdown: saved.contentMarkdown });
      }
    }).catch((failure: unknown) => {
      if (active() && !request.signal.aborted) {
        setDetailError(failure instanceof ApiError ? failure.message : "Could not load the lesson.");
      }
    });
    return () => request.abort();
  }, [active, detailAttempt, moduleId, selectedId, storageKey]);

  function remember(operation: PendingCreation | null) {
    setPending(operation);
    try {
      if (operation) {
        const raw = JSON.stringify(operation);
        if (raw.length > maxStoredLength) throw new Error("Pending lesson is too large.");
        sessionStorage.setItem(storageKey, raw);
      } else {
        sessionStorage.removeItem(storageKey);
      }
      memory.delete(storageKey);
      setStored(true);
    } catch {
      memory.set(storageKey, operation);
      setStored(false);
    }
  }

  async function run(action: () => Promise<void>) {
    if (!active() || inFlight.current || parentBusy || assignmentBusy) return;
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

  function confirmCreation(operation: PendingCreation, saved: ManagedLesson) {
    remember(null);
    setCanRetry(false);
    setCreateDraft((draft) => matchesDraft(draft, operation.request) ? emptyDraft : draft);
    setNotice(`Saved lesson: ${saved.title}.`);
    if (selectedId === null) setSelectedId(saved.id);
    void refresh();
    onCreationConfirmed();
  }

  async function sendCreation(operation: PendingCreation, retry: boolean) {
    setCanRetry(false);
    try {
      const saved = await lessonManagementApi.create(moduleId, operation.request);
      if (active()) confirmCreation(operation, saved);
    } catch (failure) {
      if (!active()) return;
      if (failure instanceof ApiError && failure.status === 409) {
        remember({ ...operation, conflict: true });
        setError(failure.message);
      } else if (!retry && invalidText(failure)) {
        remember(null);
        setError((failure as ApiError).message);
      } else {
        setError("Creation is unconfirmed. Check creation before retrying.");
      }
    }
  }

  function create(event: FormEvent) {
    event.preventDefault();
    if (writesBlocked || pending) return;
    const text = lessonTextSchema.safeParse(createDraft);
    if (!text.success) {
      setError(text.error.issues[0].message);
      return;
    }
    void run(async () => {
      if (typeof crypto.randomUUID !== "function") {
        setError("Open the site on localhost or HTTPS to generate a creation UUID.");
        return;
      }
      const operation = { request: { ...text.data, creationOperationId: crypto.randomUUID() }, conflict: false };
      setCreateDraft(text.data);
      remember(operation);
      await sendCreation(operation, false);
    });
  }

  function checkCreation(operation: PendingCreation) {
    void run(async () => {
      setCanRetry(false);
      try {
        const saved = await lessonManagementApi.recover(moduleId, operation.request.creationOperationId);
        if (!active()) return;
        if (operation.conflict) {
          setNotice("This conflicting request needs review before you clear it.");
        } else if (saved) {
          confirmCreation(operation, saved);
        } else {
          setNotice("No lesson was found for this operation. The original request may still finish.");
          setCanRetry(true);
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

  function changeLesson(operation: () => Promise<ManagedLesson>, submitted?: LessonText) {
    if (writesBlocked || !selectedId) return;
    void run(async () => {
      unconfirmedEdits.set(storageKey, { activityId: selectedId, draft: editDraft });
      try {
        const saved = await operation();
        if (!active()) return;
        unconfirmedEdits.delete(storageKey);
        setLesson(saved);
        setReview(false);
        if (submitted) {
          setEditDraft((draft) => matchesDraft(draft, submitted)
            ? { title: saved.title, contentMarkdown: saved.contentMarkdown } : draft);
        }
        setNotice(submitted ? "Lesson details saved." : saved.isPublished ? "Lesson published." : "Lesson unpublished.");
        void refresh();
      } catch (failure) {
        if (!active()) return;
        if (invalidText(failure)) {
          unconfirmedEdits.delete(storageKey);
          setError((failure as ApiError).message);
          return;
        }
        setUnconfirmed(true);
        setError("The change is unconfirmed. Check the saved lesson before another write.");
      }
    });
  }

  function save(event: FormEvent, activityId: string) {
    event.preventDefault();
    if (writesBlocked) return;
    const text = lessonTextSchema.safeParse(editDraft);
    if (!text.success) {
      setError(text.error.issues[0].message);
      return;
    }
    changeLesson(() => lessonManagementApi.edit(moduleId, activityId, text.data), editDraft);
  }

  function checkSaved(activityId: string) {
    void run(async () => {
      try {
        const saved = await lessonManagementApi.detail(moduleId, activityId);
        if (!active()) return;
        setLesson(saved);
        setDetailError("");
        unconfirmedEdits.delete(storageKey);
        setUnconfirmed(false);
        setReview(true);
        setNotice("Saved state checked. Review it against your draft before trying again.");
        void refresh();
      } catch {
        if (active()) setError("Could not check the saved lesson. Your draft is still in the form.");
      }
    });
  }

  const rows = result?.pageNumber === page ? result.data : [];
  const pages = Math.max(1, Math.ceil((result?.maxCount ?? 0) / pageSize));
  const assessmentEditorPath = (id: string) => `/instructor/assessments/manage/${encodeURIComponent(id)}?${new URLSearchParams({
    course: courseId, module: moduleId, modulePage: String(modulePage), activityPage: String(page),
  })}`;
  const codingPath = (id: string) => codingEditorPath(id, new URLSearchParams({
    course: courseId, module: moduleId, modulePage: String(modulePage), activityPage: String(page),
  }));

  return <section className="space-y-4 border-s-2 border-primary/30 ps-3 sm:ps-4" aria-label="Module activities">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <h4 className="break-words font-semibold">Activities in {moduleTitle}</h4>
      <div className="flex flex-wrap gap-2">
        <Button type="button" size="sm" variant="outline" disabled={disabled} aria-expanded={createForm === "lesson"} aria-controls="new-lesson-form"
          onClick={() => setCreateForm(createForm === "lesson" ? null : "lesson")}>
          {createForm === "lesson" ? "Hide lesson form" : <><PlusIcon aria-hidden="true" /> Add lesson</>}
        </Button>
        <Button type="button" size="sm" variant="outline" disabled={disabled} aria-expanded={createForm === "assignment"} aria-controls="new-assignment-form"
          onClick={() => setCreateForm(createForm === "assignment" ? null : "assignment")}>
          {createForm === "assignment" ? "Hide assignment form" : <><PlusIcon aria-hidden="true" /> Add assignment</>}
        </Button>
        <Button type="button" size="sm" variant="outline" disabled={disabled} aria-expanded={createForm === "assessment"}
          aria-controls="new-assessment-form" onClick={() => setCreateForm(createForm === "assessment" ? null : "assessment")}>
          {createForm === "assessment" ? "Hide assessment form" : <><PlusIcon aria-hidden="true" /> Add assessment</>}
        </Button>
        <Button type="button" size="sm" variant="outline" disabled={disabled} aria-expanded={createForm === "coding"}
          aria-controls="new-coding-form" onClick={() => setCreateForm(createForm === "coding" ? null : "coding")}>
          {createForm === "coding" ? "Hide coding problem form" : <><PlusIcon aria-hidden="true" /> Add coding problem</>}
        </Button>
      </div>
    </div>
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {!stored && <p role="status" className="text-sm text-muted-foreground">
      Session storage is unavailable. Pending creation may be lost if you reload this page.
    </p>}
    {pending && <div className="space-y-2 rounded-md border border-warning/40 bg-warning/10 p-3 text-sm">
      <p className="font-medium">{pending.conflict ? "Conflicting lesson creation" : "Pending lesson creation"} — {pending.request.title}</p>
      <div className="flex flex-wrap gap-2">
        <Button type="button" variant="outline" disabled={writesBlocked} onClick={() => checkCreation(pending)}>Check creation</Button>
        {canRetry && !pending.conflict && <Button type="button" disabled={writesBlocked}
          onClick={() => void run(() => sendCreation(pending, true))}>Retry original creation</Button>}
        {pending.conflict && <Button type="button" variant="outline" disabled={disabled} onClick={() => {
          if (!active() || inFlight.current) return;
          remember(null);
          setError("");
          setNotice("Conflict cleared. Review the activity list before creating another lesson.");
          void refresh();
        }}>Clear conflicting request</Button>}
      </div>
    </div>}
    {loading && <LoadingState label="Loading activities..." />}
    {listError && <ErrorState message={listError} onRetry={disabled ? undefined : refresh} />}
    {!loading && !listError && result?.maxCount === 0 && <p className="text-sm text-muted-foreground">This module has no activities.</p>}
    {rows.length > 0 && <ul className="divide-y">
      {rows.map((row) => {
        const { label, Icon } = activityPresentation[row.type] ?? { label: "Activity", Icon: BookOpenIcon };
        return <li key={row.id} className="flex flex-wrap items-center gap-3 py-2">
          <Icon aria-hidden="true" className="size-5 shrink-0 text-primary" />
          <div className="min-w-0 flex-1 basis-44 space-y-1">
            <p className="break-words font-medium">{row.title}</p>
            <div className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
              <span>{label} · Order {row.orderIndex}</span>
              <Badge variant={row.isPublished ? "success" : "outline"}>{row.isPublished ? "Published" : "Unpublished"}</Badge>
            </div>
          </div>
          {row.type === ActivityType.Lesson && <Button type="button" size="sm" variant="outline" disabled={writesBlocked}
            aria-pressed={row.id === selectedId} onClick={() => {
              if (!inFlight.current) {
                setAssignmentSelection(null);
                setSelectedId(row.id);
              }
            }}>Open lesson</Button>}
          {row.type === ActivityType.Assignment && <Button type="button" size="sm" variant="outline" disabled={writesBlocked}
            aria-pressed={assignmentSelection?.id === row.id}
            onClick={() => selectAssignment({ id: row.id })}>Open assignment</Button>}
          {row.type === ActivityType.Assessment && (writesBlocked ?
            <Button type="button" size="sm" variant="outline" disabled>Open assessment</Button> :
            <Button asChild size="sm" variant="outline"><Link to={assessmentEditorPath(row.id)}>Open assessment</Link></Button>)}
          {row.type === ActivityType.Problem && (writesBlocked ?
            <Button type="button" size="sm" variant="outline" disabled>Open problem</Button> :
            <Button asChild size="sm" variant="outline"><Link to={codingPath(row.id)}>Open problem</Link></Button>)}
        </li>;
      })}
    </ul>}
    {pages > 1 && <nav className="flex flex-wrap items-center gap-3" aria-label="Activity pages">
      <Button type="button" variant="outline" disabled={disabled || loading || page <= 1} onClick={() => setPage(page - 1)}>Previous</Button>
      <span className="text-sm">Page {page} of {pages}</span>
      <Button type="button" variant="outline" disabled={disabled || loading || page >= pages} onClick={() => setPage(page + 1)}>Next</Button>
    </nav>}
    <ModuleAssignmentAuthoring courseId={courseId} moduleId={moduleId} accountId={accountId} token={token}
      disabled={parentBusy || busy || assessmentBusy || codingBusy || unconfirmed} parentsPublished={parentsPublished} selection={assignmentSelection}
      createOpen={createForm === "assignment"} onCloseCreate={() => setCreateForm(null)}
      onOpenCreated={(id) => {
        if (!selectedId && !assignmentSelection) selectAssignment({ id });
      }}
      onSelect={selectAssignment} onBusy={setAssignmentBusy} onRecoveryChange={setAssignmentNeedsAttention} onSaved={(created) => {
        void refresh();
        if (created) onCreationConfirmed();
      }} />
    <ModuleAssessmentCreation moduleId={moduleId} courseId={courseId} accountId={accountId} token={token}
      disabled={parentBusy || busy || assignmentBusy || codingBusy || unconfirmed} open={createForm === "assessment"}
      onClose={() => setCreateForm(null)} editorPath={assessmentEditorPath} onBusy={setAssessmentBusy}
      onRecoveryChange={setAssessmentNeedsAttention} onSaved={(created) => {
        void refresh();
        if (created) onCreationConfirmed();
      }} />
    <ModuleCodingCreation moduleId={moduleId} courseId={courseId} token={token}
      disabled={parentBusy || busy || assignmentBusy || assessmentBusy || unconfirmed} open={createForm === "coding"}
      onClose={() => setCreateForm(null)} editorPath={codingPath} onBusy={setCodingBusy}
      onRecoveryChange={setCodingNeedsAttention} onSaved={(created) => {
        void refresh();
        if (created) onCreationConfirmed();
      }} />
    {selectedId && !lesson && !detailError && <LoadingState label="Loading lesson..." />}
    {detailError && <ErrorState message={detailError} onRetry={disabled || !selectedId ? undefined : () => {
      if (unconfirmed) checkSaved(selectedId);
      else setDetailAttempt(detailAttempt + 1);
    }} />}
    {lesson && <form onSubmit={(event) => save(event, lesson.id)} className="max-w-3xl space-y-4 border-t pt-4" aria-label="Edit lesson">
      <div className="flex flex-wrap items-center gap-2">
        <h5 className="font-semibold">Edit {lesson.title}</h5>
        <Badge variant={lesson.isPublished ? "success" : "outline"}>{lesson.isPublished ? "Published" : "Unpublished"}</Badge>
      </div>
      {lesson.isPublished && !parentsPublished && <p className="text-sm text-muted-foreground">
        Students cannot access this lesson until its course and module are published.
      </p>}
      {review && <details className="space-y-2 text-sm">
        <summary>View saved title and Markdown preview</summary>
        <p className="font-medium">{lesson.title}</p>
        <LessonPreview markdown={lesson.contentMarkdown} />
      </details>}
      <LessonFields prefix="edit-lesson" value={editDraft} onChange={(draft) => {
        setEditDraft(draft);
        if (unconfirmedEdits.has(storageKey)) unconfirmedEdits.set(storageKey, { activityId: lesson.id, draft });
      }} />
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={writesBlocked}>Save lesson details</Button>
        <Button type="button" variant="outline" disabled={writesBlocked} onClick={() =>
          changeLesson(() => lessonManagementApi.publish(moduleId, lesson.id, !lesson.isPublished))}>
          {lesson.isPublished ? "Unpublish lesson" : "Publish lesson"}
        </Button>
        {unconfirmed && <Button type="button" variant="outline" disabled={disabled} onClick={() => checkSaved(lesson.id)}>
          Check saved lesson
        </Button>}
        <Button type="button" variant="ghost" disabled={writesBlocked} onClick={() => {
          if (!inFlight.current) setSelectedId(null);
        }}>Close editor</Button>
      </div>
    </form>}
    {lesson && lesson.id === selectedId &&
      <LessonAttachmentManagement activityId={lesson.id} token={token} />}
    <form id="new-lesson-form" onSubmit={create} hidden={createForm !== "lesson"}
      className="max-w-3xl space-y-4 border-t pt-4" aria-label="Create lesson">
      <h5 className="font-semibold">New lesson</h5>
      <LessonFields prefix="new-lesson" value={createDraft} onChange={setCreateDraft} />
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={writesBlocked || !!pending || loading || !!listError}>Create unpublished lesson</Button>
        <Button type="button" variant="ghost" disabled={disabled} onClick={() => setCreateForm(null)}>Close lesson form</Button>
      </div>
    </form>
  </section>;
}

function LessonFields({ prefix, value, onChange }: {
  prefix: string; value: LessonText; onChange: (value: LessonText) => void;
}) {
  const [preview, setPreview] = useState(false);
  return <>
    <div className="space-y-2">
      <Label htmlFor={`${prefix}-title`}>Lesson title</Label>
      <Input id={`${prefix}-title`} value={value.title} maxLength={200} required
        onChange={(event) => onChange({ ...value, title: event.target.value })} />
    </div>
    <div className="space-y-2">
      <Label htmlFor={`${prefix}-markdown`}>Markdown content</Label>
      <Textarea id={`${prefix}-markdown`} value={value.contentMarkdown} maxLength={maxMarkdownLength} rows={8}
        onChange={(event) => onChange({ ...value, contentMarkdown: event.target.value })} />
    </div>
    <details className="space-y-2 text-sm" onToggle={(event) => setPreview(event.currentTarget.open)}>
      <summary>Preview Markdown</summary>
      {preview && <LessonPreview markdown={value.contentMarkdown} />}
    </details>
  </>;
}

function LessonPreview({ markdown }: { markdown: string }) {
  return markdown.trim() ? <MarkdownContent markdown={markdown} />
    : <p className="text-sm text-muted-foreground">This lesson has no written content.</p>;
}
