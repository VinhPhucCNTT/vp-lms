import { z } from "zod";
import { api } from "@/lib/api-client";
import { managedAssessmentSchema } from "./assessment-management-api";

export const authoringTypes = ["MultipleChoice", "MultipleSelect", "ShortAnswer", "TrueFalse"] as const;
export type AuthoringType = typeof authoringTypes[number];
export const questionTypeLabels: Record<AuthoringType, string> = {
  MultipleChoice: "Single choice", MultipleSelect: "Multiple select", ShortAnswer: "Short text", TrueFalse: "True/false",
};

const ownerOptions = z.object({ options: z.array(z.object({ id: z.string(), text: z.string(), isCorrect: z.boolean() })) });
const shortText = z.object({ acceptedAnswers: z.array(z.string()), isCaseSensitive: z.boolean() });
const booleanKey = z.object({ correctAnswer: z.boolean() });
export const ownerQuestionContentSchema = z.union([ownerOptions, shortText, booleanKey]);

const questionSchema = z.object({
  id: z.string().min(1), type: z.string(), prompt: z.string(), points: z.number(), orderIndex: z.number().int(),
  groupId: z.string().nullable(), bankLinked: z.boolean(), content: ownerQuestionContentSchema.nullable(), contentIssue: z.string().nullable(),
});
const groupSchema = z.object({
  id: z.string().min(1), orderIndex: z.number().int(), candidateCount: z.number().int().nonnegative(),
  drawCount: z.number().int(), pointsPerQuestion: z.number(), isDeleted: z.boolean(),
});
const revisionSchema = z.string().regex(/^[\da-f]{16}$/);
const snapshotSchema = z.object({
  settings: managedAssessmentSchema,
  questions: z.array(questionSchema), groups: z.array(groupSchema),
  readOnlyReasons: z.array(z.enum(["published", "grouped", "attemptHistory"])),
  liveQuestionCount: z.number().int().nonnegative(), participationQuestionCount: z.number().int().nonnegative().nullable(),
  availablePoints: z.number().nullable(), selectionIssue: z.string().nullable(),
  publicationIssue: z.object({ code: z.string(), message: z.string() }).nullish(),
});
const receiptSchema = z.object({ revision: revisionSchema, questionId: z.string().min(1) });

export type QuestionSnapshot = z.infer<typeof snapshotSchema>;
export type ManagedQuestion = z.infer<typeof questionSchema>;
export type QuestionContent = z.infer<typeof shortText> | z.infer<typeof booleanKey> |
  { options: { id?: string; text: string; isCorrect: boolean }[] };
export type AuthoredQuestionInput = { type: AuthoringType; prompt: string; content: QuestionContent };
export type QuestionInput = AuthoredQuestionInput & { points: number };
export type QuestionChange =
  | { kind: "create"; revision: string; input: QuestionInput; previousIds: string[] }
  | { kind: "edit"; revision: string; id: string; base: QuestionInput; input: QuestionInput }
  | { kind: "remove"; revision: string; row: ManagedQuestion }
  | { kind: "reorder"; revision: string; id: string; neighbor: string; direction: "up" | "down" };

export function inputFromQuestion(row: ManagedQuestion): QuestionInput | null {
  const { type, prompt, points, content } = row;
  if (!content) return null;
  if ((type === "MultipleChoice" || type === "MultipleSelect") && "options" in content ||
      type === "ShortAnswer" && "acceptedAnswers" in content || type === "TrueFalse" && "correctAnswer" in content) {
    return { type, prompt, points, content };
  }
  return null;
}

export function contentMatches(saved: QuestionContent, intended: QuestionContent) {
  if ("options" in saved && "options" in intended) {
    return saved.options.length === intended.options.length && intended.options.every((option, index) => {
      const actual = saved.options[index];
      return option.text === actual.text && option.isCorrect === actual.isCorrect && (!option.id || option.id === actual.id);
    });
  }
  if ("acceptedAnswers" in saved && "acceptedAnswers" in intended) {
    return saved.isCaseSensitive === intended.isCaseSensitive && saved.acceptedAnswers.length === intended.acceptedAnswers.length &&
      saved.acceptedAnswers.every((answer, index) => answer === intended.acceptedAnswers[index]);
  }
  return "correctAnswer" in saved && "correctAnswer" in intended && saved.correctAnswer === intended.correctAnswer;
}

export function questionMatches(row: ManagedQuestion, intended: QuestionInput) {
  const saved = inputFromQuestion(row);
  return saved !== null && saved.type === intended.type && saved.prompt === intended.prompt &&
    saved.points === intended.points && contentMatches(saved.content, intended.content);
}

const path = (id: string) => `/api/assessment/instructor/${encodeURIComponent(id)}/questions`;

export const assessmentQuestionManagementApi = {
  async snapshot(activityId: string, signal?: AbortSignal) {
    const snapshot = snapshotSchema.parse(await api.get<unknown>(path(activityId), { signal }));
    if (snapshot.settings.id !== activityId) throw new Error("Unexpected assessment identity.");
    return snapshot;
  },
  async write(activityId: string, change: QuestionChange, expectedSessionId: string) {
    const url = path(activityId);
    const options = { expireSessionOnAntiforgery401: true, expectedSessionId, headers: { "X-Assessment-Revision": change.revision } };
    let raw: unknown;
    switch (change.kind) {
      case "create": raw = await api.post(url, change.input, options); break;
      case "edit": raw = await api.put(`${url}/${encodeURIComponent(change.id)}`, change.input, options); break;
      case "remove": raw = await api.delete(`${url}/${encodeURIComponent(change.row.id)}`, options); break;
      case "reorder": raw = await api.post(`${url}/reorder`, { questionId: change.id, neighborId: change.neighbor }, options); break;
    }
    const saved = receiptSchema.parse(raw);
    const expected = change.kind === "remove" ? change.row.id : change.kind === "create" ? null : change.id;
    if ((expected && saved.questionId !== expected) || saved.revision <= change.revision)
      throw new Error("Unexpected question mutation receipt.");
    return saved;
  },
};
