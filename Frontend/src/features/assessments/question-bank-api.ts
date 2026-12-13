import { z } from "zod";
import { api } from "@/lib/api-client";
import {
  authoringTypes, ownerQuestionContentSchema, type AuthoredQuestionInput,
} from "./assessment-question-management-api";

const id = z.string().min(1);
const count = z.number().int().nonnegative();
const bankSchema = z.object({
  id, courseId: id, courseTitle: z.string().nullable(), name: z.string(),
  description: z.string().nullable(), questionCount: count,
});
const questionSchema = z.object({
  id, bankId: id, type: z.string(), prompt: z.string(),
  content: ownerQuestionContentSchema.nullable(), contentIssue: z.string().nullable(),
});

const pageSchema = <T extends z.ZodType>(row: T) => z.object({
  pageNumber: z.number().int().positive(), pageSize: z.number().int().positive(),
  maxCount: count, data: z.array(row),
});
const bankPage = pageSchema(bankSchema);
const questionPage = pageSchema(questionSchema);
const path = "/api/question-bank/instructor";
const bankPath = (bankId: string) => `${path}/${encodeURIComponent(bankId)}`;
const questionsPath = (bankId: string) => `${bankPath(bankId)}/questions`;
const questionPath = (bankId: string, questionId: string) => `${questionsPath(bankId)}/${encodeURIComponent(questionId)}`;
const pageQuery = (page: number) => `?pageNumber=${page}`;
const mutation = (expectedSessionId: string) => ({ expectedSessionId, expireSessionOnAntiforgery401: true });

export type ManagedQuestionBank = z.infer<typeof bankSchema>;
export type ManagedBankQuestion = z.infer<typeof questionSchema>;
export type BankMetadata = { name: string; description: string | null };

export function editInput(question: ManagedBankQuestion): AuthoredQuestionInput | undefined {
  const { prompt, content } = question;
  const type = authoringTypes.find(item => item === question.type);
  if (!type || !content) return;
  if ((type === "MultipleChoice" || type === "MultipleSelect") && "options" in content ||
    type === "ShortAnswer" && "acceptedAnswers" in content ||
    type === "TrueFalse" && "correctAnswer" in content) return { type, prompt, content };
}

export const questionBankApi = {
  async list(page: number, expectedSessionId: string, signal: AbortSignal) {
    return bankPage.parse(await api.get<unknown>(path + pageQuery(page), { expectedSessionId, signal }));
  },
  async detail(bankId: string, expectedSessionId: string, signal: AbortSignal) {
    const saved = bankSchema.parse(await api.get<unknown>(bankPath(bankId), { expectedSessionId, signal }));
    if (saved.id !== bankId) throw new Error("Unexpected bank identity.");
    return saved;
  },
  async questions(bankId: string, page: number, expectedSessionId: string, signal: AbortSignal) {
    const saved = questionPage.parse(await api.get<unknown>(questionsPath(bankId) + pageQuery(page),
      { expectedSessionId, signal }));
    if (saved.data.some(question => question.bankId !== bankId)) throw new Error("Unexpected question bank.");
    return saved;
  },
  async create(courseId: string, metadata: BankMetadata, sessionId: string) {
    const saved = bankSchema.parse(await api.post<unknown>(path, { courseId, ...metadata }, mutation(sessionId)));
    if (saved.courseId !== courseId) throw new Error("Unexpected course identity.");
    return saved;
  },
  async edit(bankId: string, metadata: BankMetadata, sessionId: string) {
    const saved = bankSchema.parse(await api.put<unknown>(bankPath(bankId), metadata, mutation(sessionId)));
    if (saved.id !== bankId) throw new Error("Unexpected bank identity.");
    return saved;
  },
  async remove(bankId: string, sessionId: string) {
    const receipt = await api.delete<unknown>(bankPath(bankId), mutation(sessionId));
    if (receipt !== undefined) throw new Error("Unexpected bank removal response.");
  },
  async saveQuestion(bankId: string, questionId: string | null, input: AuthoredQuestionInput, sessionId: string) {
    const options = mutation(sessionId);
    const response = questionId ? await api.put<unknown>(questionPath(bankId, questionId), input, options)
      : await api.post<unknown>(questionsPath(bankId), input, options);
    const saved = questionSchema.parse(response);
    if (saved.bankId !== bankId || (questionId && saved.id !== questionId))
      throw new Error("Unexpected question identity.");
    return saved;
  },
  async removeQuestion(bankId: string, questionId: string, sessionId: string) {
    const receipt = await api.delete<unknown>(questionPath(bankId, questionId), mutation(sessionId));
    if (receipt !== undefined) throw new Error("Unexpected question removal response.");
  },
};
