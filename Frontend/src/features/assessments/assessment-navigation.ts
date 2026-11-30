import type { ModuleResponse } from "@/features/courses/api/course-api";

export interface AssessmentReturn {
  courseId: string;
  module: ModuleResponse;
  modulePage: number;
  activityPage: number;
}

export function assessmentBack(state: { assessmentReturn?: AssessmentReturn } | null) {
  const origin = state?.assessmentReturn;
  return origin
    ? { to: `/student/courses/${origin.courseId}`, state, label: "Back to activities" }
    : { to: "/student/assessments", state: undefined, label: "Back to Assessments" };
}
