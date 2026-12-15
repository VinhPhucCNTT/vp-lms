import { useState, useSyncExternalStore } from "react";
import { SearchIcon, UsersIcon } from "lucide-react";
import { Link, useNavigate, useSearchParams } from "react-router-dom";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { Input } from "@/components/ui/input";
import { Button } from "@/components/ui/button";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardFooter, CardHeader } from "@/components/ui/card";
import { PageHeader } from "@/shared/components/page-header";
import { useApi } from "@/lib/use-api";
import { getToken } from "@/lib/api-client";
import { getApiSession, subscribeApiSession } from "@/lib/api-session";
import { LoadingState, ErrorState, EmptyState } from "@/shared/components/api-states";
import { courseApi } from "../api/course-api";
import { CourseCreateDialog } from "../components/course-create-dialog";
import { useInstructorReviewSession } from "../hooks/use-instructor-review-session";

type Filter = "all" | "published" | "draft";
const PAGE_SIZE = 9;

export function InstructorCourses() {
  const token = useInstructorReviewSession();
  const session = useSyncExternalStore(subscribeApiSession, getApiSession);
  return token && session?.token === token ? <OwnedCourses key={session.id} token={token} sessionId={session.id} /> : <p>Sign in as an instructor to manage courses.</p>;
}

function OwnedCourses({ token, sessionId }: { token: string; sessionId: string }) {
  const [search, setSearch] = useState("");
  const [filter, setFilter] = useState<Filter>("all");
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [params, setParams] = useSearchParams();
  const navigate = useNavigate();

  return (
    <div className="space-y-6">
      <PageHeader title="My Courses" description="Courses you have created and manage"
        breadcrumbs={[{ label: "Dashboard", href: "/instructor" }, { label: "My Courses" }]}
        actions={<CourseCreateDialog sessionId={sessionId} open={params.get("action") === "create"}
          onOpenChange={(open) => setParams((previous) => {
            const next = new URLSearchParams(previous);
            if (open) next.set("action", "create");
            else next.delete("action");
            return next;
          }, { replace: true })}
          onCreated={(course) => navigate(`/instructor/courses/${encodeURIComponent(course.id)}`, { replace: true, state: { courseCreated: course.id } })}
          onReconciled={() => { setPage(1); setRevision((value) => value + 1); }} />}
      />
      <div className="relative max-w-md">
        <SearchIcon className="absolute left-3 top-1/2 -translate-y-1/2 size-4 text-muted-foreground" />
        <Input className="pl-9" aria-label="Search course titles" placeholder="Search course titles..." maxLength={200}
          value={search} onChange={(event) => { setSearch(event.target.value); setPage(1); }} />
      </div>
      <Tabs value={filter} onValueChange={(value) => { setFilter(value as Filter); setPage(1); }}>
        <TabsList aria-label="Course publication">
          <TabsTrigger value="all">All</TabsTrigger>
          <TabsTrigger value="published">Published</TabsTrigger>
          <TabsTrigger value="draft">Unpublished</TabsTrigger>
        </TabsList>
        <TabsContent value={filter} className="space-y-4">
          <CourseResults key={JSON.stringify([search.trim(), filter, page, revision])} token={token}
            search={search.trim()} filter={filter} page={page} onPageChange={setPage} />
        </TabsContent>
      </Tabs>
    </div>
  );
}

function CourseResults({ token, search, filter, page, onPageChange }: {
  token: string; search: string; filter: Filter; page: number; onPageChange: (page: number) => void;
}) {
  const { data, loading, error, reload } = useApi((signal) =>
    courseApi.getInstructorCourses(page, PAGE_SIZE, search, filter === "all" ? undefined : filter === "published", signal));
  if (getToken() !== token) return null;
  if (loading) return <LoadingState label="Loading your courses..." />;
  if (error) return <ErrorState message={error} onRetry={reload} />;
  const pages = Math.max(1, Math.ceil((data?.maxCount ?? 0) / PAGE_SIZE));

  return (
    <>
      {!data?.data.length ? <EmptyState message="No courses found." /> : (
        <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
          {data.data.map(({ info, isPublished }) => (
            <Card key={info.id}>
              <CardHeader className="pb-2">
                <h3 className="font-semibold">{info.title}</h3>
                {info.department && <p className="break-words text-sm text-muted-foreground">{info.department.name}</p>}
                <div className="flex flex-wrap gap-2">
                  <Badge variant={isPublished ? "success" : "outline"}>{isPublished ? "Published" : "Unpublished"}</Badge>
                  <Badge variant="outline">Enrollment {info.enrollmentOpen ? "open" : "closed"}</Badge>
                </div>
                <p className="text-sm text-muted-foreground line-clamp-2">{info.description}</p>
              </CardHeader>
              <CardContent className="flex items-center gap-2 text-xs text-muted-foreground">
                <UsersIcon className="size-3" />{info.enrollmentCount} students
              </CardContent>
              <CardFooter className="justify-end border-t pt-2">
                <Button size="sm" variant="secondary" asChild>
                  <Link to={`/instructor/courses/${encodeURIComponent(info.id)}`}>View Course</Link>
                </Button>
              </CardFooter>
            </Card>
          ))}
        </div>
      )}
      {(pages > 1 || page > 1) && (
        <div className="flex items-center justify-center gap-3">
          <Button size="sm" variant="outline" disabled={page <= 1} onClick={() => onPageChange(page - 1)}>Previous</Button>
          <span className="text-sm">Page {page} of {pages}</span>
          <Button size="sm" variant="outline" disabled={page >= pages} onClick={() => onPageChange(page + 1)}>Next</Button>
        </div>
      )}
    </>
  );
}
