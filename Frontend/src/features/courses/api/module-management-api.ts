import { z } from "zod";
import { api } from "@/lib/api-client";

export const moduleMetadataSchema = z.object({
  title: z.string().trim().min(1, "Enter a module title.").max(200, "Use at most 200 characters.")
    .refine((value) => !value.includes("\0"), "Remove null characters from the title."),
  description: z.string().max(10_000, "Use at most 10,000 characters.")
    .refine((value) => !value.includes("\0"), "Remove null characters from the description."),
});

export const moduleCreationSchema = moduleMetadataSchema.extend({ creationOperationId: z.string().uuid() });
export type ModuleMetadata = z.infer<typeof moduleMetadataSchema>;
export type ModuleCreation = z.infer<typeof moduleCreationSchema>;

const moduleSchema = z.object({
  id: z.string().min(1),
  title: z.string(),
  description: z.string().nullable(),
  orderIndex: z.number().int(),
  isPublished: z.boolean(),
});

const pageSchema = z.object({
  pageNumber: z.number().int().positive(),
  pageSize: z.number().int().positive(),
  maxCount: z.number().int().nonnegative(),
  data: z.array(moduleSchema.extend({ activityCount: z.number().int().nonnegative() })),
});

export type ManagedModule = z.infer<typeof moduleSchema>;
export type ManagedModulePage = z.infer<typeof pageSchema>;

export const moduleManagementApi = {
  async list(courseId: string, page: number, pageSize: number, signal?: AbortSignal, operationId?: string) {
    const query = new URLSearchParams({ pageNumber: String(page), pageSize: String(pageSize) });
    if (operationId) query.set("creationOperationId", operationId);
    const result = pageSchema.parse(await api.get<unknown>(
      `/api/course/instructor/${encodeURIComponent(courseId)}/modules?${query}`, { signal },
    ));
    if (result.pageNumber !== page || result.pageSize !== pageSize || result.data.length > result.maxCount ||
      (operationId && (result.maxCount > 1 || result.data.length !== result.maxCount))) {
      throw new Error("Unexpected module list response.");
    }
    return result;
  },

  async create(courseId: string, request: ModuleCreation) {
    return moduleSchema.parse(await api.post<unknown>(`/api/course/${encodeURIComponent(courseId)}/modules`, request));
  },

  async edit(moduleId: string, request: ModuleMetadata) {
    const saved = moduleSchema.parse(await api.put<unknown>(`/api/module/${encodeURIComponent(moduleId)}`, request));
    if (saved.id !== moduleId) throw new Error("Module identity mismatch.");
    return saved;
  },

  async setPublication(moduleId: string, published: boolean) {
    const action = published ? "publish" : "unpublish";
    const saved = moduleSchema.parse(await api.post<unknown>(`/api/module/${action}/${encodeURIComponent(moduleId)}`));
    if (saved.id !== moduleId || saved.isPublished !== published) throw new Error("Unexpected module publication response.");
    return saved;
  },
};
