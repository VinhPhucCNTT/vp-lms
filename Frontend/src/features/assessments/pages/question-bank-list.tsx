import { useCallback, useEffect, useId, useState } from "react";
import { Link, useNavigate } from "react-router-dom";
import { ChevronRightIcon, LibraryIcon, PlusIcon } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Label } from "@/components/ui/label";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { PageHeader } from "@/shared/components/page-header";
import { courseApi } from "@/features/courses/api/course-api";
import { BankMetadataForm, BankPagination } from "../components/question-bank-controls";
import { questionBankApi } from "../question-bank-api";
import { useQuestionBankSession, useQuestionBankWorkspace } from "../use-question-bank-workspace";

const banksPath = "/instructor/question-banks";

export function QuestionBankList() {
  const session = useQuestionBankSession();
  if (!session) return <ErrorState message="Sign in as an instructor to manage question banks." />;
  return <OwnedBanks key={session.key} session={session} />;
}

function OwnedBanks({ session }: { session: { id: string; key: string } }) {
  const navigate = useNavigate();
  const [page, setPage] = useState(1);
  const [creating, setCreating] = useState(false);
  const [courseId, setCourseId] = useState("");
  const read = useCallback((signal: AbortSignal) => questionBankApi.list(page, session.id, signal), [page, session.id]);
  const { state, reload, canWrite, saving, needsRead, problem, write } = useQuestionBankWorkspace(session, read);

  function closeCreate() {
    setCreating(false);
    setCourseId("");
  }

  return (
    <div className="space-y-6">
      <PageHeader title="Question Banks" description="Manage your private question banks."
        breadcrumbs={[{ label: "Dashboard", href: "/instructor" }, { label: "Question Banks" }]}
        actions={!creating && <Button disabled={!canWrite} onClick={() => setCreating(true)}>
          <PlusIcon className="size-4" /> New bank
        </Button>} />

      {saving && <p role="status" className="text-sm text-muted-foreground">Creating bank…</p>}
      {problem && <div role="alert" className="flex flex-wrap items-center gap-3 rounded-md border p-3 text-sm">
        <p>{problem}</p>
        {needsRead && <Button size="sm" variant="outline" onClick={() => { setPage(1); reload(); }}>Check saved banks</Button>}
      </div>}
      {state.kind === "loading" && <LoadingState label="Loading question banks…" />}
      {state.kind === "error" && <ErrorState message="Question banks could not be loaded." onRetry={reload} />}
      {state.kind === "ready" && <>
        {creating && <BankMetadataForm disabled={!canWrite} canSubmit={Boolean(courseId)}
          onSave={metadata => void write(() => questionBankApi.create(courseId, metadata, session.id),
            bank => navigate(`${banksPath}/${encodeURIComponent(bank.id)}`), "Bank created.", closeCreate)}
          onCancel={closeCreate}>
          <OwnedCoursePicker selected={courseId} onSelect={setCourseId} />
        </BankMetadataForm>}
        {state.value.maxCount === 0 && <EmptyState message="You haven’t created any question banks yet." />}
        {state.value.maxCount > 0 && <p className="text-sm text-muted-foreground">
          {state.value.maxCount} {state.value.maxCount === 1 ? "bank" : "banks"}
        </p>}
        <div className="grid gap-4 md:grid-cols-2 lg:grid-cols-3">
          {state.value.data.map(bank => <Card key={bank.id} className="group transition-colors hover:border-primary/40">
            <Link to={`${banksPath}/${encodeURIComponent(bank.id)}`} className="block rounded-lg">
              <CardContent className="space-y-3 p-5">
                <div className="flex items-center gap-3">
                  <span className="flex size-9 shrink-0 items-center justify-center rounded-lg bg-primary/10 text-primary">
                    <LibraryIcon className="size-4" />
                  </span>
                  <div className="min-w-0">
                    <h2 className="break-words text-sm font-semibold group-hover:text-primary">{bank.name}</h2>
                    <p className="text-xs text-muted-foreground">{bank.courseTitle ?? "Course unavailable"}</p>
                  </div>
                </div>
                {bank.description && <p className="line-clamp-2 break-words text-sm text-muted-foreground">{bank.description}</p>}
                <div className="flex items-center justify-between">
                  <Badge variant="outline">{bank.questionCount} {bank.questionCount === 1 ? "question" : "questions"}</Badge>
                  <ChevronRightIcon className="size-4 text-muted-foreground" />
                </div>
              </CardContent>
            </Link>
          </Card>)}
        </div>
        <BankPagination {...state.value} label="Question bank pages" disabled={saving || creating || needsRead}
          onPage={next => { setPage(next); reload(); }} />
      </>}
    </div>
  );
}

function OwnedCoursePicker({ selected, onSelect }: { selected: string; onSelect: (value: string) => void }) {
  const field = useId();
  const [page, setPage] = useState(1);
  const [retry, setRetry] = useState(0);
  const [data, setData] = useState<Awaited<ReturnType<typeof courseApi.getInstructorCourses>> | null>(null);
  const [error, setError] = useState(false);

  useEffect(() => {
    const request = new AbortController();
    void courseApi.getInstructorCourses(page, 10, "", undefined, request.signal).then(
      saved => { if (!request.signal.aborted) setData(saved); },
      () => { if (!request.signal.aborted) setError(true); },
    );
    return () => request.abort();
  }, [page, retry]);

  if (error) return <ErrorState message="Your courses could not be loaded."
    onRetry={() => { setError(false); setRetry(current => current + 1); }} />;
  if (!data) return <LoadingState label="Loading your courses…" />;
  if (data.maxCount === 0) return <div className="space-y-2 text-sm">
    <p>Create a course before creating your first question bank.</p>
    <Button asChild variant="outline" size="sm"><Link to="/instructor/courses">Manage courses</Link></Button>
  </div>;

  return (
    <div className="space-y-2">
      <Label htmlFor={field}>Course</Label>
      <select id={field} required value={selected} onChange={event => onSelect(event.target.value)}
        className="block min-h-9 w-full rounded-md border bg-background px-3 text-sm">
        <option value="">Select an owned course</option>
        {data.data.map(({ info }) => <option key={info.id} value={info.id}>{info.title}</option>)}
      </select>
      <BankPagination {...data} label="Owned course pages" onPage={next => {
        setData(null);
        onSelect("");
        setPage(next);
      }} />
    </div>
  );
}
