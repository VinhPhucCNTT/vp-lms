import { ArrowLeftIcon } from "lucide-react";
import { Link, useParams } from "react-router-dom";
import { Button } from "@/components/ui/button";
import { StudentAssignmentPanel } from "@/features/assignments/components/student-assignment-panel";
import { EmptyState } from "@/shared/components/api-states";

export function StudentAssignmentDetailPage() {
  const { assignmentId: activityId } = useParams<{ assignmentId: string }>();

  return (
    <div className="max-w-4xl mx-auto space-y-4">
      <Button variant="ghost" size="sm" asChild>
        <Link to="/student/assignments"><ArrowLeftIcon className="size-4 mr-1" />Assignments</Link>
      </Button>
      {activityId
        ? <StudentAssignmentPanel key={activityId} activityId={activityId} />
        : <EmptyState message="This assignment is unavailable." />}
    </div>
  );
}
