import { useCallback, useLayoutEffect, useRef, useState, useSyncExternalStore, type FormEvent } from "react";
import { Link, useLocation, useParams } from "react-router-dom";
import { ArrowLeftIcon } from "lucide-react";
import { AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription, AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger } from "@/components/ui/alert-dialog";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { ApiError } from "@/lib/api-client";
import { ErrorState, LoadingState } from "@/shared/components/api-states";
import { courseApi, courseCreateSchema, type CourseCreateRequest, type CourseSetResponse } from "../api/course-api";
import { CourseBackground } from "../components/course-background";
import { CourseModuleManagement } from "../components/course-module-management";
import { useInstructorReviewSession } from "../hooks/use-instructor-review-session";

import { getApiSession, subscribeApiSession } from "@/lib/api-session";
import { isStaleDepartment } from "@/features/departments/department-api";
import { DepartmentPicker, useDepartmentChoices } from "../components/department-picker";

export function InstructorCourseDetail() {
  const { courseId } = useParams<{ courseId: string }>();
  const token = useInstructorReviewSession();
  const location = useLocation();
  const session = useSyncExternalStore(subscribeApiSession, getApiSession);
  if (!token || !courseId || session?.token !== token) return <p>Course details are unavailable.</p>;
  return <CourseManagement key={JSON.stringify([session.id, courseId])} sessionId={session.id} token={token} courseId={courseId}
    created={location.state?.courseCreated === courseId} />;
}

function CourseManagement({ token, sessionId, courseId, created }: { token: string; sessionId: string; courseId: string; created: boolean }) {
  const choices = useDepartmentChoices(sessionId);
  const [course, setCourse] = useState<CourseSetResponse | null>(null);
  const [draft, setDraft] = useState<Partial<CourseCreateRequest>>({});
  const [readState, setReadState] = useState<"loading" | "ready" | "failed" | "unavailable">("loading");
  const [mutationError, setMutationError] = useState("");
  const [uncertain, setUncertain] = useState(false);
  const [notice, setNotice] = useState(created ? "Course created." : "");
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState("content");
  const [contentNeedsAttention, setContentNeedsAttention] = useState(false);
  const mounted = useRef(false);
  const saveRequest = useRef<AbortController | null>(null);
  const unconfirmedDepartment = useRef<{ id: string | null } | null>(null);
  const pending = useRef(false);
  const read = useRef<AbortController | null>(null);
  const active = useCallback(() => mounted.current && getApiSession()?.id === sessionId, [sessionId]);

  const refresh = useCallback(async () => {
    if (!active()) return;
    read.current?.abort();
    const request = new AbortController();
    read.current = request;
    setReadState("loading");
    try {
      const saved = await courseApi.getOwnedCourse(courseId, request.signal, sessionId);
      if (!active() || request.signal.aborted) return;
      if (saved.id !== courseId) throw new Error("Course identity mismatch.");
      setCourse(saved);
      if (unconfirmedDepartment.current) {
        const intended = unconfirmedDepartment.current.id;
        const stored = saved.department?.id ?? null;
        setNotice(stored === intended
          ? "The stored department matches your selection."
          : "The stored department differs from your selection. Review it before saving again.");
        if (stored === intended) setDraft((previous) => previous.departmentId === intended
          ? { title: previous.title, description: previous.description } : previous);
        unconfirmedDepartment.current = null;
      }
      setReadState("ready");
    } catch (err) {
      if (!active() || request.signal.aborted) return;
      setReadState(err instanceof ApiError && err.status === 404 ? "unavailable" : "failed");
    }
  }, [active, courseId, sessionId]);

  useLayoutEffect(() => {
    mounted.current = true;
    void refresh();
    return () => {
      mounted.current = false;
      read.current?.abort();
      saveRequest.current?.abort();
    };
  }, [refresh]);

  async function mutate(operation: (signal: AbortSignal) => Promise<CourseSetResponse>, success: string, patch?: Partial<CourseCreateRequest>) {
    if (!active() || pending.current || readState !== "ready") return;
    pending.current = true;
    const request = new AbortController();
    saveRequest.current = request;
    setBusy(true);
    setNotice("");
    setMutationError("");
    setUncertain(false);
    try {
      const saved = await operation(request.signal);
      if (!active()) return;
      if (saved.id !== courseId) throw new Error("Course identity mismatch.");
      setCourse(saved);
      if (patch) setDraft((previous) => ({
        ...(patch.departmentId === undefined && previous.departmentId !== undefined ? { departmentId: previous.departmentId } : {}),
      }));
      setNotice(success);
      await refresh();
    } catch (err) {
      if (!active()) return;
      if (!(err instanceof ApiError) || err.status === 0 || err.status >= 500) {
        if (patch?.departmentId !== undefined) unconfirmedDepartment.current = { id: patch.departmentId };
        setUncertain(true);
        setMutationError("The change may have been saved. Check the stored course before making another change.");
        setReadState("failed");
      } else {
        if (isStaleDepartment(err)) choices.reload();
        setMutationError(err.message);
        if (err.status === 404) setReadState("unavailable");
      }
    } finally {
      pending.current = false;
      if (active()) setBusy(false);
    }
  }

  if (getApiSession()?.id !== sessionId) return null;
  const back = (
    <Link to="/instructor/courses" className="inline-flex items-center gap-2 text-sm text-muted-foreground hover:text-foreground">
      <ArrowLeftIcon className="size-4" /> Back to My Courses
    </Link>
  );

  if (!course || readState === "unavailable") {
    return <div className="space-y-6">
      {back}
      {notice && <p role="status" className="text-sm">{notice}</p>}
      {readState === "loading" ? <LoadingState label="Loading course..." /> :
        <ErrorState message={readState === "unavailable" ? "Course details are unavailable." : "Could not load course details."}
          onRetry={refresh} />}
    </div>;
  }

  const disabled = busy || readState !== "ready";
  const pendingEdit = Object.values(draft).some((value) => value !== undefined);
  const title = draft.title ?? course.title;
  const description = draft.description ?? course.description ?? "";
  const savedDepartmentId = course.department?.id ?? null;
  const departmentId = draft.departmentId === undefined ? savedDepartmentId : draft.departmentId;
  const canSaveAssociation = !choices.loading && !choices.error &&
    (departmentId === null || choices.data?.some((row) => row.id === departmentId));

  function save(event: FormEvent) {
    event.preventDefault();
    if (disabled || pending.current || !course) return;
    const result = courseCreateSchema.safeParse({ title, description });
    if (!result.success) {
      setMutationError(result.error.issues[0].message);
      return;
    }
    const patch: Partial<CourseCreateRequest> = {};
    if (draft.title !== undefined && result.data.title !== course.title) patch.title = result.data.title;
    if (draft.description !== undefined && result.data.description !== (course.description ?? "")) patch.description = result.data.description;
    if (canSaveAssociation && departmentId !== savedDepartmentId) patch.departmentId = departmentId;
    if (Object.keys(patch).length === 0) {
      if (departmentId !== savedDepartmentId) {
        setMutationError("Check the selected department before saving the association.");
        return;
      }
      setDraft({});
      setMutationError("");
      return;
    }
    void mutate((signal) => courseApi.updateCourse(courseId, patch, { signal, expectedSessionId: sessionId }), "Course details saved.", patch);
  }

  return (
    <div className="space-y-4">
      {back}
      <div className="space-y-2">
        <h1 className="break-words text-2xl font-bold tracking-tight">{course.title}</h1>
        <div className="flex flex-wrap gap-2">
          <Badge variant={course.isPublished ? "success" : "outline"}>{course.isPublished ? "Published" : "Unpublished"}</Badge>
          <Badge variant="outline">Enrollment {course.enrollmentOpen ? "open" : "closed"}</Badge>
        </div>
        {course.department && <p className="break-words text-sm text-muted-foreground">{course.department.name}</p>}
        {course.backgroundFileId && <CourseBackground fileId={course.backgroundFileId} className="h-28 w-full rounded-md object-cover" />}
      </div>
      {notice && <p role="status" className="text-sm">{notice}</p>}
      {mutationError && (!uncertain || readState !== "ready") &&
        <p role="alert" className="text-sm text-destructive">{mutationError}</p>}
      {readState === "failed" && <ErrorState message={notice ? "The change was saved, but refreshing the course failed." : "Could not confirm the stored course."}
        onRetry={refresh} />}
      {busy && <p role="status" className="text-sm text-muted-foreground">Saving or checking the course...</p>}
      <Tabs value={tab} onValueChange={setTab} className="space-y-4">
        <TabsList aria-label="Course management">
          <TabsTrigger value="content">Course content</TabsTrigger>
          <TabsTrigger value="settings">Course settings</TabsTrigger>
        </TabsList>
        {tab === "settings" && contentNeedsAttention && <div role="status" className="flex flex-wrap items-center gap-3 rounded-md border border-warning/40 bg-warning/10 px-3 py-2 text-sm">
          <span>A module or activity change needs confirmation.</span>
          <Button size="sm" variant="outline" onClick={() => setTab("content")}>Review course content</Button>
        </div>}
        {tab === "content" && uncertain && <div role="status" className="flex flex-wrap items-center gap-3 rounded-md border border-warning/40 bg-warning/10 px-3 py-2 text-sm">
          <span>A course settings change needs review.</span>
          <Button size="sm" variant="outline" onClick={() => setTab("settings")}>Review course settings</Button>
        </div>}
        {/* Keep the management tree mounted while settings are visible. */}
        <TabsContent value="content" forceMount className="data-[state=inactive]:hidden">
          <CourseModuleManagement courseId={courseId} accountId={course.instructorId} token={token} courseBusy={disabled}
            coursePublished={course.isPublished} onRecoveryChange={setContentNeedsAttention} />
        </TabsContent>
        <TabsContent value="settings" forceMount className="space-y-6 data-[state=inactive]:hidden">
          <section className="space-y-4" aria-labelledby="course-details-heading">
            <h2 id="course-details-heading" className="text-lg font-semibold">Course details</h2>
            <form onSubmit={save} className="space-y-4">
              <div className="space-y-2">
                <Label htmlFor="course-title">Title</Label>
                <Input id="course-title" required maxLength={200} value={title} disabled={busy}
                  onChange={(event) => setDraft((previous) => ({ ...previous, title: event.target.value }))} />
              </div>
              <div className="space-y-2">
                <Label htmlFor="course-description">Description (optional)</Label>
                <Textarea id="course-description" maxLength={10000} value={description} disabled={busy}
                  onChange={(event) => setDraft((previous) => ({ ...previous, description: event.target.value }))} />
              </div>
              <DepartmentPicker id="course-department" value={departmentId} saved={course.department}
                choices={choices} onChange={(id) => setDraft((previous) => ({ ...previous, departmentId: id }))} disabled={disabled} />
              {!canSaveAssociation && departmentId !== savedDepartmentId &&
                <p className="text-sm text-muted-foreground">Other detail changes can be saved while the department selection is pending.</p>}
              {uncertain && readState === "ready" && (
                <div role="status" className="space-y-1 text-sm text-muted-foreground">
                  <p>Stored course checked. Review its saved values before trying again.</p>
                  {pendingEdit && <p>Saved description — {course.description || "Empty"}</p>}
                </div>
              )}
              <Button type="submit" disabled={disabled || !pendingEdit}>Save details</Button>
            </form>
          </section>
          <section className="space-y-3 border-t pt-5" aria-labelledby="course-availability-heading">
            <h2 id="course-availability-heading" className="text-lg font-semibold">Publication and enrollment</h2>
            <div className="flex flex-wrap gap-3">
              {course.isPublished ? (
                <AlertDialog>
                  <AlertDialogTrigger asChild><Button variant="outline" disabled={disabled}>Unpublish course</Button></AlertDialogTrigger>
                  <AlertDialogContent>
                    <AlertDialogHeader>
                      <AlertDialogTitle>Unpublish this course?</AlertDialogTitle>
                      <AlertDialogDescription>
                        Students will lose access to the course and its activities. Existing enrollments, submissions and grades are retained.
                        In-progress activities may be interrupted. Assessment deadlines continue to apply.
                      </AlertDialogDescription>
                    </AlertDialogHeader>
                    <AlertDialogFooter>
                      <AlertDialogCancel>Cancel</AlertDialogCancel>
                      <AlertDialogAction variant="destructive"
                        onClick={() => void mutate((signal) => courseApi.setPublication(courseId, false, { signal, expectedSessionId: sessionId }), "Course unpublished.")}>
                        Unpublish course
                      </AlertDialogAction>
                    </AlertDialogFooter>
                  </AlertDialogContent>
                </AlertDialog>
              ) : (
                <Button variant="outline" disabled={disabled}
                  onClick={() => void mutate((signal) => courseApi.setPublication(courseId, true, { signal, expectedSessionId: sessionId }), "Course published.")}>Publish course</Button>
              )}
              <Button variant="outline" disabled={disabled} onClick={() => {
                const open = !course.enrollmentOpen;
                void mutate((signal) => courseApi.updateCourse(courseId, { enrollmentOpen: open }, { signal, expectedSessionId: sessionId }), open ? "Enrollment opened." : "Enrollment closed.");
              }}>{course.enrollmentOpen ? "Close enrollment" : "Open enrollment"}</Button>
            </div>
          </section>
        </TabsContent>
      </Tabs>
    </div>
  );
}
