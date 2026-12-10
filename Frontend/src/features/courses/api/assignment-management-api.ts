import { z } from "zod";
import { api, ApiError } from "@/lib/api-client";
import { lessonTextSchema } from "./lesson-management-api";

export const assignmentTextSchema = lessonTextSchema.extend({
  title: z.string().transform((value) => value.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, ""))
    .pipe(z.string().min(1, "Enter an assignment title.").max(200, "Use at most 200 title characters.")
      .refine((value) => !value.includes("\0"), "Remove null characters from the title.")),
});

export const submissionModes = ["Text", "File", "Both"] as const;
export const submissionModeLabels = { Text: "Text", File: "File", Both: "Text or files, or both" };
const nullableInteger = z.number().int().nullable();
const settingsSchema = z.object({
  submissionType: z.enum(submissionModes),
  allowedExtensions: z.array(z.string()).nullable(),
  maxFileSizeKb: nullableInteger,
  maxFileCount: nullableInteger,
  minTextLength: nullableInteger,
  maxTextLength: nullableInteger,
  openDate: z.string().datetime({ offset: true }).nullable(),
  closeDate: z.string().datetime({ offset: true }).nullable(),
});

export const assignmentCreationSchema = assignmentTextSchema.merge(settingsSchema).extend({
  creationOperationId: z.string().uuid(),
});
export type AssignmentCreation = z.infer<typeof assignmentCreationSchema>;

const managedSchema = settingsSchema.extend({
  id: z.string().min(1),
  moduleId: z.string().min(1),
  title: z.string(),
  contentMarkdown: z.string(),
  orderIndex: z.number().int(),
  isPublished: z.boolean(),
  creationOperationId: z.string().uuid().nullable(),
});
const recoverySchema = z.object({ assignment: managedSchema.nullable() });
export type ManagedAssignment = z.infer<typeof managedSchema>;

function managed(value: unknown, moduleId: string, activityId?: string, operationId?: string) {
  const saved = managedSchema.parse(value);
  if (saved.moduleId !== moduleId || (activityId !== undefined && saved.id !== activityId) ||
      (operationId !== undefined && saved.creationOperationId !== operationId.toLowerCase())) {
    throw new Error("Unexpected assignment identity.");
  }
  return saved;
}

const modulePath = (id: string) => `/api/module/instructor/${encodeURIComponent(id)}`;
const assignmentPath = (id: string) => `/api/assignment/instructor/${encodeURIComponent(id)}`;

export function assignmentErrorCode(error: ApiError) {
  const body = error.body as { code?: string } | null;
  return body?.code;
}

export const assignmentManagementApi = {
  async create(moduleId: string, request: AssignmentCreation) {
    return managed(await api.post<unknown>(`${modulePath(moduleId)}/assignments`, request),
      moduleId, undefined, request.creationOperationId);
  },
  async recover(moduleId: string, operationId: string) {
    const result = recoverySchema.parse(await api.get<unknown>(
      `${modulePath(moduleId)}/assignment-creations/${encodeURIComponent(operationId)}`));
    return result.assignment === null ? null : managed(result.assignment, moduleId, undefined, operationId);
  },
  async detail(moduleId: string, activityId: string, signal?: AbortSignal) {
    return managed(await api.get<unknown>(assignmentPath(activityId), { signal }), moduleId, activityId);
  },
  async edit(moduleId: string, activityId: string, text: z.infer<typeof assignmentTextSchema>) {
    const saved = managed(await api.put<unknown>(assignmentPath(activityId), text), moduleId, activityId);
    if (saved.title !== text.title || saved.contentMarkdown !== text.contentMarkdown)
      throw new Error("Unexpected saved assignment content.");
    return saved;
  },
  async publish(moduleId: string, activityId: string, isPublished: boolean) {
    const saved = managed(await api.post<unknown>(`${assignmentPath(activityId)}/set-publish`, { isPublished }),
      moduleId, activityId);
    if (saved.isPublished !== isPublished) throw new Error("Unexpected assignment publication state.");
    return saved;
  },
};
