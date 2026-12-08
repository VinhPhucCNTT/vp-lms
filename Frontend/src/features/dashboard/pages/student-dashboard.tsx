import { BookOpenIcon, FileTextIcon, ClipboardCheckIcon, TrendingUpIcon, CodeIcon } from "lucide-react";
import { Link } from "react-router-dom";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Button } from "@/components/ui/button";
import { StatCard } from "@/shared/components/stat-card";
import { PageHeader } from "@/shared/components/page-header";
import { Badge } from "@/components/ui/badge";
import { api } from "@/lib/api-client";
import { UnavailableCourseCard } from "@/features/courses/components/unavailable-course-card";
import { LoadingState, ErrorState } from "@/shared/components/api-states";
import { useApi } from "@/lib/use-api";
import { courseApi, StudentCourseResponse } from "@/features/courses/api/course-api";
import { useAuth } from "@/features/auth/auth-context";
import { PaginatedResponse } from "@/shared/types";

export function StudentDashboard() {
  const { user } = useAuth();
  const { data: enrolledCourses, loading, error, reload } = useApi<PaginatedResponse<StudentCourseResponse>>(() => courseApi.getEnrolledCourses());

  const { data: stats, loading: loadingStats, error: statsError, reload: reloadStats } = useApi((signal) =>
    api.get<{ activeCourses: number; pendingAssign: number; pendingAssessments: number; pendingProblems: number }>(
      "/api/dashboard/student", { signal }));

  return (
    <div className="space-y-6">
      <PageHeader title={`Welcome back, ${user?.firstName ?? ""}!`} description="Here's an overview of your academic progress" />

      {loadingStats ? <LoadingState label="Loading activity counts..." /> :
        statsError ? <ErrorState message={statsError} onRetry={reloadStats} /> : stats && (
          <div className="grid gap-4 md:grid-cols-2 lg:grid-cols-4">
            <StatCard title="Active Courses" value={stats.activeCourses} icon={<BookOpenIcon className="size-5" />} variant="info" />
            <StatCard title="Pending Assignments" value={stats.pendingAssign} icon={<FileTextIcon className="size-5" />} variant="warning" />
            <StatCard title="Pending Assessments" value={stats.pendingAssessments} icon={<ClipboardCheckIcon className="size-5" />} variant="warning" />
            <StatCard title="Coding Problems" value={stats.pendingProblems} icon={<CodeIcon className="size-5" />} variant="success" />
          </div>
        )}

      {loading ? (
        <LoadingState label="Loading your courses..." />
      ) : error ? (
        <ErrorState message={error} onRetry={reload} />
      ) : (
        <div className="grid gap-6 lg:grid-cols-3">
          <div className="lg:col-span-2 space-y-6">
            <Card>
              <CardHeader>
                <div className="flex items-center justify-between">
                  <div>
                    <CardTitle>My Courses</CardTitle>
                    <CardDescription>Your enrolled courses</CardDescription>
                  </div>
                  <Link to="/student/courses"><Button variant="outline" size="sm">View All</Button></Link>
                </div>
              </CardHeader>
              <CardContent>
                {!enrolledCourses || enrolledCourses.data.length === 0 ? (
                  <div className="text-center py-12 text-muted-foreground">
                    You are not enrolled in any courses yet.{" "}
                    <Link to="/student/explore" className="text-primary underline">Explore courses</Link>
                  </div>
                ) : (
                  <div className="grid gap-4 sm:grid-cols-2">
                    {enrolledCourses.data.slice(0, 4).map((course) => course.unavailable ? (
                      <UnavailableCourseCard key={course.unavailable.id} />
                    ) : (
                      <Card key={course.info.id}>
                        <CardHeader className="p-4 pb-2">
                          <div className="flex items-start justify-between gap-2">
                            <Link className="font-semibold hover:underline" to={`/student/courses/${encodeURIComponent(course.info.id)}`}>
                              {course.info.title}
                            </Link>
                            <Badge variant="secondary">Enrolled</Badge>
                          </div>
                        </CardHeader>
                        <CardContent className="p-4 pt-0">
                          <p className="text-sm text-muted-foreground line-clamp-2">{course.info.description}</p>
                        </CardContent>
                      </Card>
                    ))}
                  </div>
                )}
              </CardContent>
            </Card>
          </div>

          <div className="space-y-6">
            <Card>
              <CardHeader>
                <CardTitle className="flex items-center gap-2"><TrendingUpIcon className="size-5" />Progress Overview</CardTitle>
                <CardDescription>Your academic performance</CardDescription>
              </CardHeader>
              <CardContent className="space-y-4">
                <p className="text-sm text-muted-foreground">Progress data will appear once you complete activities.</p>
              </CardContent>
            </Card>
          </div>
        </div>
      )}
    </div>
  );
}
