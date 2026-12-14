import { z } from "zod";
import { api } from "@/lib/api-client";

export const codingDraftSchema = z.object({
  title: z.string(), statement: z.string(), constraints: z.string().nullable(),
  difficulty: z.enum(["Unspecified", "Easy", "Medium", "Hard"]),
});
export const codingCreationSchema = codingDraftSchema.extend({ creationOperationId: z.string().uuid() });
export type CodingDraft = z.infer<typeof codingDraftSchema>;
export type CodingCreation = z.infer<typeof codingCreationSchema>;
export type CodingCase = { id?: string; input: string; expectedOutput: string; isVisible: boolean };
export type CodingSummary = {
  id: string; courseId: string; moduleId: string; title: string; difficulty: string; isPublished: boolean;
  courseTitle: string; moduleTitle: string;
};
export type ManagedCoding = CodingDraft & {
  id: string; courseId: string; moduleId: string; timeLimitMs: number; memoryLimitMb: number;
  isPublished: boolean; hasRetainedSubmissions: boolean; parentsPublished: boolean; revision: string;
  profiles: { id: string; name: string; language: string }[];
  cases: CodingCase[]; publicationIssue: string | null;
};
type CodingPage = { pageNumber: number; pageSize: number; maxCount: number; data: CodingSummary[] };

const root = "/api/coding-problems/instructor";
const problem = (id: string) => root + "/" + encodeURIComponent(id);
const modulePath = (id: string) => "/api/module/instructor/" + encodeURIComponent(id);
const mutation = (expectedSessionId: string) => ({ expectedSessionId, expireSessionOnAntiforgery401: true });

export const codingManagementApi = {
  create: (id: string, input: CodingCreation, session: string) =>
    api.post<ManagedCoding>(modulePath(id) + "/coding-problems", input, mutation(session)),
  recover: (id: string, operation: string, expectedSessionId: string) =>
    api.get<{ problem: ManagedCoding | null }>(modulePath(id) + "/coding-problem-creations/" + encodeURIComponent(operation), { expectedSessionId }),
  get: (id: string, expectedSessionId: string, signal?: AbortSignal) =>
    api.get<ManagedCoding>(problem(id), { expectedSessionId, signal }),
  list: (page: number, expectedSessionId: string, signal: AbortSignal) =>
    api.get<CodingPage>(root + "?pageNumber=" + page, { expectedSessionId, signal }),
  edit: (id: string, draft: CodingDraft, expectedRevision: string, session: string) =>
    api.put<ManagedCoding>(problem(id), { ...draft, expectedRevision }, mutation(session)),
  cases: (id: string, cases: CodingCase[], expectedRevision: string, session: string) =>
    api.put<ManagedCoding>(problem(id) + "/test-cases", { cases, expectedRevision }, mutation(session)),
  publish: (id: string, isPublished: boolean, expectedRevision: string, session: string) =>
    api.post<ManagedCoding>(problem(id) + "/set-publish", { isPublished, expectedRevision }, mutation(session)),
};

export function codingEditorPath(id: string, context?: URLSearchParams) {
  return "/instructor/coding-problems/manage/" + encodeURIComponent(id) + (context ? "?" + context.toString() : "");
}
