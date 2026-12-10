import { Badge } from "@/components/ui/badge";
import { CourseCard } from "@/shared/components/course-card";
import { PageHeader } from "@/shared/components/page-header";
import { courses } from "@/shared/data/courses";

export function AdminCourseCatalog() {
  return (
    <div className="space-y-6">
      <PageHeader title="Course Catalog" description="Browse a read-only catalog of sample courses."
        breadcrumbs={[{ label: "Dashboard", href: "/admin" }, { label: "Courses" }]}
        actions={<Badge variant="outline">Interface prototype · Sample data</Badge>} />
      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {courses.map((course) => <CourseCard key={course.id} course={course} variant="compact" />)}
      </div>
    </div>
  );
}
