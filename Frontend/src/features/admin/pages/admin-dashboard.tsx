import { UsersIcon, BookOpenIcon, ActivityIcon, ShieldCheckIcon } from "lucide-react";
import { Link } from "react-router-dom";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { StatCard } from "@/shared/components/stat-card";
import { PageHeader } from "@/shared/components/page-header";
import { EmptyState } from "@/shared/components/api-states";
import { courses } from "@/shared/data/courses";
import { sampleAuditLogs, sampleUsers } from "../admin-sample-data";

export function AdminDashboard() {
  const userCounts = {
    student: sampleUsers.filter((user) => user.role === "student").length,
    instructor: sampleUsers.filter((user) => user.role === "instructor").length,
    admin: sampleUsers.filter((user) => user.role === "admin").length,
  };

  return (
    <div className="space-y-6">
      <PageHeader title="Admin Dashboard" description="Overview of sample accounts, courses, and audit events."
        actions={<Badge variant="outline">Interface prototype · Sample data</Badge>} />

      <div className="grid gap-4 md:grid-cols-3">
        <StatCard title="Total Users" value={sampleUsers.length} icon={<UsersIcon className="size-5" />} variant="info" />
        <StatCard title="Published Courses" value={courses.filter((course) => course.status === "published").length} icon={<BookOpenIcon className="size-5" />} variant="success" />
        <StatCard title="Audit Events" value={sampleAuditLogs.length} icon={<ActivityIcon className="size-5" />} />
      </div>

      <div className="grid gap-6 lg:grid-cols-3">
        <div className="lg:col-span-2 space-y-6">
          <Card>
            <CardHeader>
              <CardTitle>Accounts by role</CardTitle>
              <CardDescription>Sample account distribution</CardDescription>
            </CardHeader>
            <CardContent>
              <div className="grid gap-4 sm:grid-cols-3">
                <div className="text-center p-4 bg-muted rounded-lg"><p className="text-2xl font-bold">{userCounts.student}</p><p className="text-sm text-muted-foreground">Students</p></div>
                <div className="text-center p-4 bg-muted rounded-lg"><p className="text-2xl font-bold">{userCounts.instructor}</p><p className="text-sm text-muted-foreground">Instructors</p></div>
                <div className="text-center p-4 bg-muted rounded-lg"><p className="text-2xl font-bold">{userCounts.admin}</p><p className="text-sm text-muted-foreground">Admins</p></div>
              </div>
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <div className="flex items-center justify-between">
                <div>
                  <CardTitle>Sample Audit Activity</CardTitle>
                  <CardDescription>Example system changes and user actions</CardDescription>
                </div>
                <Button asChild variant="outline" size="sm"><Link to="/admin/audit">View sample audit log</Link></Button>
              </div>
            </CardHeader>
            <CardContent className="space-y-3">
              {sampleAuditLogs.slice(0, 3).map((item) => (
                <div key={item.id} className="flex items-center justify-between p-3 rounded-lg border bg-card">
                  <div className="space-y-1">
                    <p className="text-sm font-medium">{item.details}</p>
                    <p className="text-xs text-muted-foreground">by {item.userName}</p>
                  </div>
                  <span className="text-xs text-muted-foreground">{item.timestamp}</span>
                </div>
              ))}
            </CardContent>
          </Card>
        </div>

        <div className="space-y-6">
          <Card>
            <CardHeader>
              <CardTitle className="flex items-center gap-2"><ShieldCheckIcon className="size-5" />Browse samples</CardTitle>
            </CardHeader>
            <CardContent className="space-y-2">
              <Button asChild variant="outline" className="w-full justify-start"><Link to="/admin/users"><UsersIcon className="size-4" />View sample users</Link></Button>
              <Button asChild variant="outline" className="w-full justify-start"><Link to="/admin/courses"><BookOpenIcon className="size-4" />View sample courses</Link></Button>
            </CardContent>
          </Card>

        </div>
      </div>
    </div>
  );
}

export function AdminUnavailable({ title }: { title: string }) {
  return (
    <div className="space-y-6">
      <PageHeader title={title} breadcrumbs={[{ label: "Dashboard", href: "/admin" }, { label: title }]} />
      <EmptyState message={`${title} are unavailable in this administrator preview.`} />
    </div>
  );
}
