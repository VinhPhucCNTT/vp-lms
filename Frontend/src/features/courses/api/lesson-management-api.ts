import { z } from "zod";
import { ActivityType } from "@/features/activity/activity-api";
import { api } from "@/lib/api-client";
import { lessonAttachmentSchema } from "@/features/activity/lesson-attachments-api";

const attachmentListSchema = z.array(lessonAttachmentSchema);
const attachmentRecoverySchema = z.discriminatedUnion("state", [
  z.object({ state: z.literal("saved"), attachment: lessonAttachmentSchema }),
  z.object({ state: z.literal("removed"), attachment: z.null().optional() }),
  z.object({ state: z.literal("absent"), attachment: z.null().optional() }),
]);

function attachmentPath(activityId: string) {
  return `/api/lesson/instructor/${encodeURIComponent(activityId)}/attachments`;
}

type AttachmentRequest = { expectedSessionId: string; signal: AbortSignal };

export const maxMarkdownLength = 100_000;
export const lessonTextSchema = z.object({
  title: z.string().transform((value) => value.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, ""))
    .pipe(z.string().min(1, "Enter a lesson title.").max(200, "Use at most 200 title characters.")
      .refine((value) => !value.includes("\0"), "Remove null characters from the title.")),
  contentMarkdown: z.string().max(maxMarkdownLength, "Use at most 100,000 Markdown characters.")
    .refine((value) => !value.includes("\0"), "Remove null characters from Markdown."),
});
export const lessonCreationSchema = lessonTextSchema.extend({ creationOperationId: z.string().uuid() });
export type LessonText = z.infer<typeof lessonTextSchema>;
export type LessonCreation = z.infer<typeof lessonCreationSchema>;

const activitySchema = z.object({
  id: z.string().min(1),
  type: z.nativeEnum(ActivityType),
  title: z.string(),
  orderIndex: z.number().int(),
  isPublished: z.boolean(),
});
const pageSchema = z.object({
  pageNumber: z.number().int().positive(),
  pageSize: z.number().int().positive(),
  maxCount: z.number().int().nonnegative(),
  data: z.array(activitySchema),
});
const managedSchema = activitySchema.omit({ type: true }).extend({
  moduleId: z.string().min(1),
  contentMarkdown: z.string(),
  creationOperationId: z.string().uuid().nullable(),
});
const recoverySchema = z.object({ lesson: managedSchema.nullable() });
export type ManagedLesson = z.infer<typeof managedSchema>;
export type ManagedActivityPage = z.infer<typeof pageSchema>;

function managed(value: unknown, moduleId: string, activityId?: string) {
  const saved = managedSchema.parse(value);
  if (saved.moduleId !== moduleId || (activityId !== undefined && saved.id !== activityId)) {
    throw new Error("Unexpected lesson identity.");
  }
  return saved;
}

function managedCreation(value: unknown, moduleId: string, operationId: string) {
  const saved = managed(value, moduleId);
  if (saved.creationOperationId !== operationId.toLowerCase()) throw new Error("Unexpected lesson creation identity.");
  return saved;
}

export const lessonManagementApi = {
  async attachments(activityId: string, options: AttachmentRequest) {
    return attachmentListSchema.parse(await api.get<unknown>(attachmentPath(activityId), options));
  },

  async uploadAttachment(activityId: string, operationId: string, file: File, options: AttachmentRequest) {
    const form = new FormData();
    form.append("file", file);
    return lessonAttachmentSchema.parse(await api.put<unknown>(
      `${attachmentPath(activityId)}/uploads/${encodeURIComponent(operationId)}`, form, options));
  },

  async recoverAttachment(activityId: string, operationId: string, options: AttachmentRequest) {
    return attachmentRecoverySchema.parse(await api.get<unknown>(
      `${attachmentPath(activityId)}/uploads/${encodeURIComponent(operationId)}`, options));
  },

  removeAttachment(activityId: string, fileId: string, options: AttachmentRequest) {
    return api.delete<void>(`${attachmentPath(activityId)}/${encodeURIComponent(fileId)}`, options);
  },

  async list(moduleId: string, pageNumber: number, pageSize: number, signal: AbortSignal) {
    const query = new URLSearchParams({ pageNumber: String(pageNumber), pageSize: String(pageSize) });
    const page = pageSchema.parse(await api.get<unknown>(
      `/api/module/instructor/${encodeURIComponent(moduleId)}/activities?${query}`, { signal }));
    if (page.pageNumber !== pageNumber || page.pageSize !== pageSize ||
      page.data.length > Math.min(pageSize, page.maxCount)) {
      throw new Error("Unexpected activity page.");
    }
    return page;
  },

  async detail(moduleId: string, activityId: string, signal?: AbortSignal) {
    return managed(await api.get<unknown>(`/api/lesson/instructor/${encodeURIComponent(activityId)}`, { signal }), moduleId, activityId);
  },

  async recover(moduleId: string, operationId: string) {
    const result = recoverySchema.parse(await api.get<unknown>(
      `/api/module/instructor/${encodeURIComponent(moduleId)}/lesson-creations/${encodeURIComponent(operationId)}`));
    return result.lesson === null ? null : managedCreation(result.lesson, moduleId, operationId);
  },

  async create(moduleId: string, request: LessonCreation) {
    return managedCreation(await api.post<unknown>(`/api/lesson/${encodeURIComponent(moduleId)}`, request),
      moduleId, request.creationOperationId);
  },

  async edit(moduleId: string, activityId: string, text: LessonText) {
    const saved = managed(await api.put<unknown>(`/api/lesson/${encodeURIComponent(activityId)}`, text), moduleId, activityId);
    if (saved.title !== text.title || saved.contentMarkdown !== text.contentMarkdown) {
      throw new Error("Unexpected saved lesson content.");
    }
    return saved;
  },

  async publish(moduleId: string, activityId: string, isPublished: boolean) {
    const saved = managed(await api.post<unknown>(
      `/api/lesson/${encodeURIComponent(activityId)}/set-publish`, { isPublished }), moduleId, activityId);
    if (saved.isPublished !== isPublished) throw new Error("Unexpected lesson publication state.");
    return saved;
  },
};
