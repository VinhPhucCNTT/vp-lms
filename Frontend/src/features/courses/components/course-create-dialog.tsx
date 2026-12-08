import { useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { Link } from "react-router-dom";
import { PlusIcon } from "lucide-react";
import { ApiError, getToken } from "@/lib/api-client";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog";
import { courseApi, courseCreateSchema, type CourseSetResponse } from "../api/course-api";

interface Props {
  token: string;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onCreated: (course: CourseSetResponse) => void;
  onReconciled: () => void;
}

export function CourseCreateDialog({ token, open, onOpenChange, onCreated, onReconciled }: Props) {
  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [check, setCheck] = useState<{ title: string; uncertain: boolean } | null>(null);
  const [existingId, setExistingId] = useState<string | null>(null);
  const pending = useRef(false);
  const mounted = useRef(false);
  const read = useRef<AbortController | null>(null);
  useLayoutEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      read.current?.abort();
    };
  }, []);
  const active = () => mounted.current && getToken() === token;

  async function create(event: FormEvent) {
    event.preventDefault();
    if (!active() || pending.current || check || existingId) return;
    const result = courseCreateSchema.safeParse({ title, description });
    if (!result.success) {
      setError(result.error.issues[0].message);
      return;
    }
    pending.current = true;
    setBusy(true);
    setError("");
    try {
      const course = await courseApi.createCourse(result.data);
      if (active()) onCreated(course);
    } catch (err) {
      if (!active()) return;
      if (!(err instanceof ApiError) || err.status === 0 || err.status >= 500) {
        setCheck({ title: result.data.title, uncertain: true });
        setError("The course may already have been created. Check My Courses before trying again.");
      } else {
        // A browser can replay a write when the connection closes before the response headers.
        if (err.status === 409) setCheck({ title: result.data.title, uncertain: false });
        setError(err.message);
      }
    } finally {
      pending.current = false;
      if (active()) setBusy(false);
    }
  }

  async function reconcile() {
    if (!active() || pending.current || check === null) return;
    pending.current = true;
    const request = new AbortController();
    read.current = request;
    setBusy(true);
    setError("");
    try {
      let match: string | null = null;
      for (let page = 1; ; page++) {
        const result = await courseApi.getInstructorCourses(page, 100, check.title, undefined, request.signal);
        if (!active() || request.signal.aborted) return;
        match = result.data.find(({ info }) => info.title === check.title)?.info.id ?? null;
        if (match || page * result.pageSize >= result.maxCount) break;
      }
      setExistingId(match);
      setCheck(null);
      setError(match ? "A course with this title is already saved." : "No exact title match was found. Review My Courses before retrying.");
      onReconciled();
    } catch {
      if (active() && !request.signal.aborted) setError("Could not check My Courses. Try the check again.");
    } finally {
      pending.current = false;
      if (active()) setBusy(false);
    }
  }

  return (
    <Dialog open={open} onOpenChange={(next) => { if (!pending.current) onOpenChange(next); }}>
      <DialogTrigger asChild>
        <Button variant="outline"><PlusIcon className="size-4 mr-2" />Create course</Button>
      </DialogTrigger>
      <DialogContent className="sm:max-w-sm">
        <form onSubmit={create} className="space-y-5">
          <DialogHeader>
            <DialogTitle>Create a new course</DialogTitle>
            <DialogDescription>New courses are unpublished and closed for enrollment.</DialogDescription>
          </DialogHeader>
          <div className="space-y-2">
            <Label htmlFor="new-course-title">Title</Label>
            <Input id="new-course-title" required maxLength={200} value={title} disabled={busy}
              onChange={(event) => {
                setTitle(event.target.value);
                if (existingId || (check && !check.uncertain)) {
                  setExistingId(null);
                  setCheck(null);
                  setError("");
                }
              }} />
          </div>
          <div className="space-y-2">
            <Label htmlFor="new-course-description">Description (optional)</Label>
            <Textarea id="new-course-description" maxLength={10000} value={description} disabled={busy}
              onChange={(event) => setDescription(event.target.value)} />
          </div>
          {error && <p role={existingId ? "status" : "alert"} className="text-sm">{error}</p>}
          <DialogFooter>
            <Button type="button" variant="outline" disabled={busy} onClick={() => onOpenChange(false)}>Cancel</Button>
            {check ? (
              <Button type="button" onClick={reconcile} disabled={busy}>{busy ? "Checking..." : "Check My Courses"}</Button>
            ) : existingId ? (
              <Button asChild><Link to={`/instructor/courses/${encodeURIComponent(existingId)}`}>Open saved course</Link></Button>
            ) : (
              <Button type="submit" disabled={busy}>{busy ? "Creating..." : "Create course"}</Button>
            )}
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
