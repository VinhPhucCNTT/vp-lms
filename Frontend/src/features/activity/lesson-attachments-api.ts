import { z } from "zod";
import { api } from "@/lib/api-client";

export const lessonAttachmentSchema = z.object({
  id: z.string().min(1),
  originalFileName: z.string().min(1),
  sizeInBytes: z.number().int().positive(),
});
export type LessonAttachment = z.infer<typeof lessonAttachmentSchema>;

export function downloadLessonAttachment(activityId: string, fileId: string, sessionId: string, signal: AbortSignal) {
  return api.getBlob(`/api/lesson/${encodeURIComponent(activityId)}/attachments/${encodeURIComponent(fileId)}`,
    { expectedSessionId: sessionId, signal });
}
