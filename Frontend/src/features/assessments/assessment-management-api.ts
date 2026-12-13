import { z } from "zod";
import { api, ApiError } from "@/lib/api-client";
import { maxMarkdownLength } from "@/features/courses/api/lesson-management-api";

const timestamp = z.string().datetime({ offset: true }).nullable();
const settingsSchema = z.object({
  title: z.string().transform((value) => value.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, ""))
    .pipe(z.string().min(1, "Enter an assessment title.").max(200, "Use at most 200 title characters.")
      .refine((text) => !text.includes("\0"), "Remove null characters from the title.")),
  description: z.string().max(maxMarkdownLength, "Use at most 100,000 description characters.")
    .refine((text) => !text.includes("\0"), "Remove null characters from the description."),
  timeLimitMinutes: z.number().int().min(1).max(1440),
  maxAttempts: z.number().int().min(1).max(100),
  availableFrom: timestamp,
  availableUntil: timestamp,
  showResults: z.boolean(),
});

export const assessmentCreationSchema = settingsSchema.extend({ creationOperationId: z.string().uuid() }).strict();
export const assessmentEditSchema = settingsSchema.partial().strict();
export type AssessmentCreation = z.infer<typeof assessmentCreationSchema>;
export type AssessmentEdit = z.infer<typeof assessmentEditSchema>;

export const managedAssessmentSchema = z.object({
  id: z.string().min(1), moduleId: z.string().min(1), title: z.string(), description: z.string(), orderIndex: z.number().int(),
  isPublished: z.boolean(), creationOperationId: z.string().uuid().nullable(), passwordRequired: z.boolean(),
  timeLimitMinutes: z.union([z.number(), z.enum(["NaN", "Infinity", "-Infinity"])]),
  maxAttempts: z.number().int(), availableFrom: timestamp, availableUntil: timestamp, showResults: z.boolean(),
  revision: z.string().regex(/^[\da-f]{16}$/),
});
const recoverySchema = z.object({ assessment: managedAssessmentSchema.nullable() });
const passwordStatusSchema = z.object({ passwordRequired: z.boolean() });
export type ManagedAssessment = z.infer<typeof managedAssessmentSchema>;

function managed(value: unknown, expected: { moduleId?: string; activityId?: string; operationId?: string }) {
  const saved = managedAssessmentSchema.parse(value);
  if ((expected.moduleId !== undefined && saved.moduleId !== expected.moduleId) ||
      (expected.activityId !== undefined && saved.id !== expected.activityId) ||
      (expected.operationId !== undefined && saved.creationOperationId !== expected.operationId.toLowerCase())) {
    throw new Error("Unexpected assessment identity.");
  }
  return saved;
}

export function matchesAssessmentEdit(saved: ManagedAssessment, edit: AssessmentEdit) {
  return Object.entries(edit).every(([field, value]) => {
    const actual = saved[field as keyof AssessmentEdit];
    if ((field === "availableFrom" || field === "availableUntil") && typeof actual === "string" && typeof value === "string") {
      // The form submits whole seconds. A stored fractional second is a different value.
      return new Date(actual).toISOString() === value && !/\.\d{3}\d*[1-9]\d*Z$/.test(actual);
    }
    return actual === value;
  });
}

export function definiteAssessmentRejection(error: unknown): error is ApiError {
  if (!(error instanceof ApiError)) return false;
  const code = (error.body as { code?: string } | null)?.code;
  return error.status === 413 || (error.status === 400 &&
    (code?.startsWith("assessment.invalid_") === true || code === "antiforgery.invalid"));
}

const modulePath = (id: string) => `/api/module/instructor/${encodeURIComponent(id)}`;
const assessmentPath = (id: string) => `/api/assessment/instructor/${encodeURIComponent(id)}`;
const passwordPath = (id: string) => `/api/assessments/${encodeURIComponent(id)}/password`;
const mutationOptions = { expireSessionOnAntiforgery401: true };

export const assessmentManagementApi = {
  async create(moduleId: string, request: AssessmentCreation) {
    return managed(await api.post<unknown>(`${modulePath(moduleId)}/assessments`, request, mutationOptions),
      { moduleId, operationId: request.creationOperationId });
  },
  async recover(moduleId: string, operationId: string) {
    const result = recoverySchema.parse(await api.get<unknown>(
      `${modulePath(moduleId)}/assessment-creations/${encodeURIComponent(operationId)}`));
    return result.assessment === null ? null : managed(result.assessment, { moduleId, operationId });
  },
  async detail(activityId: string, signal?: AbortSignal) {
    return managed(await api.get<unknown>(assessmentPath(activityId), { signal }), { activityId });
  },
  async edit(activityId: string, request: AssessmentEdit, expectedRevision: string, expectedSessionId: string) {
    const saved = managed(await api.put<unknown>(assessmentPath(activityId), { ...request, expectedRevision },
      { ...mutationOptions, expectedSessionId }), { activityId });
    if (!matchesAssessmentEdit(saved, request)) throw new Error("Unexpected saved assessment settings.");
    return saved;
  },
  async publish(activityId: string, isPublished: boolean, expectedRevision: string, expectedSessionId: string) {
    const saved = managed(await api.post<unknown>(`${assessmentPath(activityId)}/set-publish`,
      { isPublished, expectedRevision }, { ...mutationOptions, expectedSessionId }), { activityId });
    if (saved.isPublished !== isPublished || saved.revision < expectedRevision)
      throw new Error("Unexpected assessment publication response.");
    return saved;
  },
  async passwordStatus(activityId: string, expectedSessionId: string, signal?: AbortSignal) {
    return passwordStatusSchema.parse(await api.get<unknown>(passwordPath(activityId), { expectedSessionId, signal }));
  },
  async setPassword(activityId: string, password: string, expectedSessionId: string) {
    const status = passwordStatusSchema.parse(await api.post<unknown>(passwordPath(activityId), password,
      { ...mutationOptions, expectedSessionId }));
    if (status.passwordRequired !== (password.length > 0)) throw new Error("Unexpected assessment password status.");
    return status;
  },
};
