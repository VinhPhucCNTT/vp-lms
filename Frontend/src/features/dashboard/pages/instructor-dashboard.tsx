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
import type { Course } from "@/types";

export function InstructorDashboard() {
  const token = useInstructorReviewSession();
  return token ? <Dashboard key={token} token={token} /> : <ErrorState message="Sign in again to view the dashboard." />;
}

function Dashboard({ token }: { token: string }) {
  const { user } = useAuth();
  const { data: stats, loading, error, reload } = useApi<InstructorStatsResponse>(() => instructorApi.getStats());
  const pending = useApi(() => instructorApi.getPendingSubmissions());
  const { data: recentCourses } = useApi<Course[]>(() => instructorApi.getRecentCourses());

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
        actions={<Link to="/instructor/courses?action=create"><Button>New Course</Button></Link>}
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
        <div className="lg:col-span-2 space-y-6">
          <Card>
            <CardHeader>
              <div className="flex items-center justify-between">
                <div>
                  <CardTitle>Pending Submissions</CardTitle>
                  <CardDescription>Assignments waiting to be graded</CardDescription>
                </div>
                <Link to="/instructor/submissions"><Button variant="outline" size="sm">View All</Button></Link>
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

          <Card>
            <CardHeader>
              <div className="flex items-center justify-between">
                <div>
                  <CardTitle>Recent Courses</CardTitle>
                  <CardDescription>Your most recently active courses</CardDescription>
                </div>
                <Link to="/instructor/courses"><Button variant="outline" size="sm">All Courses</Button></Link>
              </div>
            </CardHeader>
            <CardContent>
              <div className="space-y-3">
                {(!recentCourses || recentCourses.length === 0) && (
                  <p className="text-sm text-muted-foreground text-center py-4">No courses yet.</p>
                )}
                {recentCourses?.slice(0, 3).map((course) => (
                  <div key={course.id} className="flex items-center justify-between p-3 rounded-lg border bg-card">
                    <div className="space-y-1">
                      <div className="flex items-center gap-2">
                        <Badge variant="outline">{course.code}</Badge>
                        <span className="font-medium">{course.title}</span>
                      </div>
                      <div className="flex items-center gap-3 text-xs text-muted-foreground">
                        <span>{course.enrolledCount} students</span>
                        <span className="text-border">·</span>
                        <span>{course.status}</span>
                      </div>
                    </div>
                    <Badge variant={course.status === "published" ? "success" : "secondary"} className="shrink-0">{course.status}</Badge>
                  </div>
                ))}
              </div>
            </CardContent>
          </Card>
        </div>

        <div>
          <Card>
            <CardHeader>
              <CardTitle>Recent Announcements</CardTitle>
            </CardHeader>
            <CardContent>
              <div className="space-y-3">
                <Link to="/instructor/announcements"><Button variant="outline" size="sm" className="w-full">Manage Announcements</Button></Link>
              </div>
            </CardContent>
          </Card>
        </div>
      </div>
    </div>
  );
}
