import { api } from "@/lib/api-client";
import type { ActivityResponse } from "./activity-api";
import type { LessonAttachment } from "./lesson-attachments-api";

export interface LessonResponse {
  activityInfo: ActivityResponse & {
    availableFrom: string | null;
    availableUntil: string | null;
    createdAt: string;
    updatedAt: string;
  };
  info: { contentMarkdown: string; attachments: LessonAttachment[] };
}

export function getLesson(activityId: string, expectedSessionId?: string, signal?: AbortSignal): Promise<LessonResponse> {
  return api.get<LessonResponse>(`/api/lesson/${encodeURIComponent(activityId)}`, { expectedSessionId, signal });
}
