import { z } from "zod";
import { api } from "@/lib/api-client";

export const codingLanguages = { Python: "Python 3", C: "C17", Cpp: "C++17" } as const;
export const codingLanguageSchema = z.enum(["Python", "C", "Cpp"]);
export const codingDraftSchema = z.object({
  title: z.string(), statement: z.string(), constraints: z.string().nullable(),
  difficulty: z.enum(["Unspecified", "Easy", "Medium", "Hard"]),
  languages: z.array(codingLanguageSchema).optional(),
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
  availableFrom: string | null; availableUntil: string | null;
};
export type CodingAvailability = Partial<Pick<ManagedCoding, "availableFrom" | "availableUntil">>;
type CodingPage = { pageNumber: number; pageSize: number; maxCount: number; data: CodingSummary[] };

export function savedCodingDraft(problem: ManagedCoding) {
  const languages = codingLanguageSchema.options.filter((language) =>
    problem.profiles.some((profile) => profile.language === language));
  return codingDraftSchema.parse({ ...problem, languages });
}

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
  availability: (id: string, dates: CodingAvailability, expectedRevision: string, session: string) =>
    api.put<ManagedCoding>(problem(id) + "/availability", { ...dates, expectedRevision }, mutation(session)),
  cases: (id: string, cases: CodingCase[], expectedRevision: string, session: string) =>
    api.put<ManagedCoding>(problem(id) + "/test-cases", { cases, expectedRevision }, mutation(session)),
  publish: (id: string, isPublished: boolean, expectedRevision: string, session: string) =>
    api.post<ManagedCoding>(problem(id) + "/set-publish", { isPublished, expectedRevision }, mutation(session)),
};

export function codingEditorPath(id: string, context?: URLSearchParams) {
  return "/instructor/coding-problems/manage/" + encodeURIComponent(id) + (context ? "?" + context.toString() : "");
}
