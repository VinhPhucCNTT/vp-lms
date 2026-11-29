import { api } from "@/lib/api-client";
import type { ActivityResponse } from "./activity-api";

export interface LessonResponse {
  activityInfo: ActivityResponse & {
    availableFrom: string | null;
    availableUntil: string | null;
    createdAt: string;
    updatedAt: string;
  };
  info: { contentMarkdown: string };
}

export function getLesson(activityId: string): Promise<LessonResponse> {
  return api.get<LessonResponse>(`/api/lesson/${encodeURIComponent(activityId)}`);
}
