import { useEffect } from "react";
import { UsersIcon, BookOpenIcon, FileTextIcon, BarChart3Icon } from "lucide-react";
import { Link } from "react-router-dom";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { StatCard } from "@/shared/components/stat-card";
import { PageHeader } from "@/shared/components/page-header";
import { LoadingState, ErrorState } from "@/shared/components/api-states";
import { useApi } from "@/lib/use-api";
import { useAuth } from "@/features/auth/auth-context";
import { instructorApi, subscribeToAssignmentGrades, type InstructorStatsResponse } from "@/features/courses/api/instructor-api";
import { useInstructorReviewSession } from "@/features/courses/hooks/use-instructor-review-session";
import { getToken } from "@/lib/api-client";
import { courseApi } from "@/features/courses/api/course-api";

export function InstructorDashboard() {
  const token = useInstructorReviewSession();
  return token ? <Dashboard key={token} token={token} /> : <ErrorState message="Sign in again to view the dashboard." />;
}

function Dashboard({ token }: { token: string }) {
  const { user } = useAuth();
  const { data: stats, loading, error, reload } = useApi<InstructorStatsResponse>(() => instructorApi.getStats());
  const pending = useApi(() => instructorApi.getPendingSubmissions());
  const courses = useApi((signal) => courseApi.getInstructorCourses(1, 3, "", undefined, signal));

  const reloadPending = pending.reload;
  useEffect(() => subscribeToAssignmentGrades(() => {
    reload();
    reloadPending();
  }), [reload, reloadPending]);

  if (getToken() !== token) return <ErrorState message="Sign in again to view the dashboard." />;
  if (loading) return <LoadingState label="Loading dashboard..." />;
  if (error) return <ErrorState message={error} onRetry={reload} />;
  if (!stats) return null;

  return (
    <div className="space-y-6">
      <PageHeader
        title={`Welcome back, ${user?.firstName ?? "Instructor"}!`}
        description="Here's an overview of your courses and student submissions"
        actions={<Button asChild><Link to="/instructor/courses?action=create">New Course</Link></Button>}
      />

      <div className="grid gap-4 md:grid-cols-2 lg:grid-cols-4">
        <StatCard title="Total Students" value={stats.totalStudents} icon={<UsersIcon className="size-5" />} variant="info" />
        <StatCard title="Active Courses" value={`${stats.coursesPublished} / ${stats.coursesTotal}`} icon={<BookOpenIcon className="size-5" />} variant="success" description="published / total" />
        <Card>
          <CardContent className="p-6">
            <div className="flex items-start justify-between">
              <div className="space-y-2">
                <p className="text-sm text-muted-foreground">Pending Submissions</p>
                <p className="text-2xl font-bold">{stats.pendingSubmissions}</p>
                <div className="flex items-center gap-2 flex-wrap">
                  <Badge variant="outline" className="text-xs gap-1"><FileTextIcon className="size-3" />{stats.pendingAssignments} assignments</Badge>
                  {/* <Badge variant="outline" className="text-xs gap-1"><ClipboardCheckIcon className="size-3" />{stats.pendingAssessments} quizzes</Badge> */}
                </div>
              </div>
              <div className="size-10 rounded-lg bg-warning/10 flex items-center justify-center"><FileTextIcon className="size-5 text-warning" /></div>
            </div>
          </CardContent>
        </Card>
        <StatCard title="Graded This Week" value={stats.gradedThisWeek} icon={<BarChart3Icon className="size-5" />} />
      </div>

      <div className="grid gap-6 lg:grid-cols-3">
        <Card className="lg:col-span-2">
          <CardHeader>
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div>
                <CardTitle>Pending Submissions</CardTitle>
                <CardDescription>Assignments waiting to be graded</CardDescription>
              </div>
              <Button asChild variant="outline" size="sm"><Link to="/instructor/submissions" aria-label="View all submissions">View all</Link></Button>
            </div>
          </CardHeader>
          <CardContent className="space-y-3">
            {pending.loading && <LoadingState label="Loading pending submissions…" />}
            {pending.error && <ErrorState message={pending.error} onRetry={pending.reload} />}
            {!pending.loading && !pending.error && pending.data?.length === 0 && (
              <p className="text-sm text-muted-foreground text-center py-4">No pending submissions.</p>
            )}
            {!pending.loading && !pending.error && pending.data?.map((item) => (
              <div key={item.submissionId} className="flex items-center justify-between gap-3 p-3 rounded-lg border bg-card">
                <div className="space-y-1">
                  <p className="font-medium text-sm">{item.studentName}</p>
                  <p className="text-sm text-muted-foreground">{item.assignmentTitle}</p>
                  <div className="flex items-center gap-2">
                    <Badge variant="outline" className="text-xs">{item.courseTitle}</Badge>
                    <time className="text-xs text-muted-foreground" dateTime={item.submittedOn}>
                      {new Date(item.submittedOn).toLocaleString()}
                    </time>
                  </div>
                </div>
                <Button asChild size="sm" variant="outline">
                  <Link to={{ pathname: "/instructor/submissions", search: new URLSearchParams({ submission: item.submissionId }).toString() }}>
                    Review
                  </Link>
                </Button>
              </div>
            ))}
          </CardContent>
        </Card>

        <Card className="self-start">
          <CardHeader>
            <div className="flex flex-wrap items-center justify-between gap-2">
              <CardTitle>My Courses</CardTitle>
              <Button asChild variant="outline" size="sm"><Link to="/instructor/courses" aria-label="View all courses">View all</Link></Button>
            </div>
          </CardHeader>
          <CardContent className="space-y-2">
            {courses.loading ? <LoadingState label="Loading your courses…" /> :
              courses.error ? <ErrorState message={courses.error} onRetry={courses.reload} /> :
              courses.data?.data.length === 0 ? <p className="text-sm text-muted-foreground">No courses yet.</p> :
              courses.data && <ul className="divide-y">
                {courses.data.data.map(({ info, isPublished }) => (
                  <li key={info.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
                    <div className="min-w-0">
                    <Link className="break-words font-medium hover:underline" to={`/instructor/courses/${encodeURIComponent(info.id)}`}>
                      {info.title}
                    </Link>
                      {info.department && <p className="break-words text-sm text-muted-foreground">{info.department.name}</p>}
                    </div>
                    <Badge variant={isPublished ? "success" : "outline"}>{isPublished ? "Published" : "Unpublished"}</Badge>
                  </li>
                ))}
              </ul>}
          </CardContent>
        </Card>
      </div>
    </div>
  );
}
