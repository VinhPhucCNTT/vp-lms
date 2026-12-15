import { ApiError, api } from "@/lib/api-client";

export interface DepartmentSummary {
  id: string;
  name: string;
}

type RequestContext = { signal: AbortSignal; expectedSessionId: string };
const adminPath = "/api/admin/departments";

export function isStaleDepartment(error: unknown) {
  return error instanceof ApiError && error.status === 409 && typeof error.body === "object" &&
    error.body !== null && "code" in error.body && error.body.code === "course.department_unavailable";
}

export const departmentApi = {
  async list(context: RequestContext) {
    const rows = await api.get<DepartmentSummary[]>("/api/departments", context);
    if (!Array.isArray(rows) || rows.some((row) => typeof row?.id !== "string" || typeof row?.name !== "string")) {
      throw new Error("Could not confirm the department list.");
    }
    return rows;
  },
  create: (name: string, context: RequestContext) =>
    api.post<DepartmentSummary>(adminPath, { name }, context),
  rename: (id: string, name: string, context: RequestContext) =>
    api.patch<DepartmentSummary>(adminPath + "/" + encodeURIComponent(id), { name }, context),
  remove: (id: string, context: RequestContext) =>
    api.delete<void>(adminPath + "/" + encodeURIComponent(id), context),
};
