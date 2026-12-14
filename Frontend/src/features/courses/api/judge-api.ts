import { z } from "zod";
import { api, ApiError } from "@/lib/api-client";
import type { Problem } from "@/types";

interface StudentProblemExample {
  id: string;
  input: string;
  expectedOutput: string;
}

interface StudentCompilerProfile {
  id: string;
  name: string;
  language: string;
}

export type AvailabilityState = "NotYetOpen" | "Open" | "Closed";

export interface StudentCodingProblem {
  activityId: string;
  courseId: string;
  title: string;
  problemStatementMarkdown: string;
  constraintsMarkdown: string | null;
  difficulty: string;
  timeLimitMs: number;
  memoryLimitMb: number;
  examples: StudentProblemExample[];
  compilerProfiles: StudentCompilerProfile[];
  executionEnabled?: boolean;
  nativeExecutionEnabled?: boolean;
  availableFrom: string | null;
  availableUntil: string | null;
  availabilityState: AvailabilityState;
  availabilityCheckedAt: string;
}

export function isSubmissionId(value: unknown): value is string {
  return typeof value === "string" && /\S/u.test(value) && value !== "." && value !== "..";
}

const submissionIdSchema = z.string().refine(isSubmissionId);
const statuses = ["Queued", "Running", "Accepted", "Failed", "SystemError", "CompilationError"] as const;
const outcomeSchema = z.enum(["Passed", "Failed", "Unevaluated"]);
const receiptSchema = z.object({
  submissionId: submissionIdSchema,
  status: z.enum([...statuses, "Unknown"]),
});
const submissionResultSchema = z.object({
  id: submissionIdSchema,
  activityId: z.string(),
  sourceCode: z.string(),
  compilerProfile: z.object({ id: z.string(), name: z.string(), language: z.string() }).nullable(),
  status: z.enum(statuses),
  diagnostic: z.string().nullable(),
  visibleResults: z.array(z.object({
    testCaseId: z.string(),
    outcome: outcomeSchema,
    stdout: z.string().nullable(),
    runtimeDiagnostic: z.string().nullable(),
  })),
  hiddenResults: z.array(z.object({ outcome: outcomeSchema })),
});

export type SubmissionReceipt = z.infer<typeof receiptSchema>;
export type SubmissionResult = z.infer<typeof submissionResultSchema>;
export type SubmissionResponse =
  | { kind: "receipt"; receipt: SubmissionReceipt; dispatchFailed: boolean }
  | { kind: "rejected"; message: string; refreshProfiles?: boolean; availability?: "NotYetOpen" | "Closed" }
  | { kind: "uncertain" };

export function isPendingStatus(status: SubmissionReceipt["status"]) {
  return status === "Queued" || status === "Running" || status === "Unknown";
}

function submissionPath(activityId: string) {
  return `/api/coding-submissions/${encodeURIComponent(activityId)}`;
}

function classifySubmitError(error: unknown): SubmissionResponse {
  if (!(error instanceof ApiError)) return { kind: "uncertain" };

  const body = error.body;
  const code = body && typeof body === "object" && "code" in body ? body.code : null;
  if (error.status === 503 && code === "judge.dispatch_failed") {
    const receipt = receiptSchema.safeParse(body);
    return receipt.success && receipt.data.status === "SystemError"
      ? { kind: "receipt", receipt: receipt.data, dispatchFailed: true }
      : { kind: "uncertain" };
  }
  if (error.status === 503 && code === "judge.execution_unavailable") {
    return { kind: "rejected", message: "Code judging is temporarily unavailable. No submission was created." };
  }
  if (error.status === 409 && code === "judge.active_submission") {
    return { kind: "rejected", message: "You already have a submission being judged. It may be for another problem." };
  }
  if (error.status === 409 && (code === "judge.not_yet_open" || code === "judge.closed")) {
    const closed = code === "judge.closed";
    return {
      kind: "rejected",
      message: closed ? "The submission window had closed. No submission was created."
        : "The submission window had not opened. No submission was created.",
      availability: closed ? "Closed" : "NotYetOpen",
    };
  }
  if (error.status === 429) {
    return { kind: "rejected", message: "Too many submission requests. Wait before trying again." };
  }
  if (error.status === 401) {
    return { kind: "rejected", message: "Your session has expired. Please sign in again." };
  }
  if (error.status === 403 || error.status === 404) {
    return { kind: "rejected", message: "Submission is unavailable for this account or problem." };
  }
  if (error.status === 400) {
    switch (code) {
      case "judge.invalid_profile":
        return { kind: "rejected", message: "This compiler profile is no longer eligible. Refresh the problem and select an available profile.", refreshProfiles: true };
      case "judge.invalid_source":
      case "judge.source_too_large":
        return { kind: "rejected", message: error.message };
      case "antiforgery.invalid":
        return { kind: "rejected", message: "The request could not be verified. Try submitting again." };
      default:
        return { kind: "rejected", message: "The server rejected the submission request." };
    }
  }
  return { kind: "uncertain" };
}

export const judgeApi = {
  async getCourseProblems(_courseId: string): Promise<Problem[]> {
    // Course-level problem listing is not part of the current backend API.
    return [];
  },

  getProblem(activityId: string, signal?: AbortSignal): Promise<StudentCodingProblem> {
    return api.get<StudentCodingProblem>(`/api/coding-problems/${encodeURIComponent(activityId)}`, { signal });
  },

  async submit(activityId: string, request: { profileId: string; sourceCode: string }): Promise<SubmissionResponse> {
    try {
      const receipt = receiptSchema.safeParse(await api.post<unknown>(submissionPath(activityId), request));
      return receipt.success
        ? { kind: "receipt", receipt: receipt.data, dispatchFailed: false }
        : { kind: "uncertain" };
    } catch (error) {
      return classifySubmitError(error);
    }
  },

  async getSubmission(activityId: string, submissionId: string, signal: AbortSignal): Promise<SubmissionResult> {
    const result = submissionResultSchema.parse(await api.get<unknown>(
      `${submissionPath(activityId)}/${encodeURIComponent(submissionId)}`, { signal },
    ));
    if (result.id !== submissionId || result.activityId !== activityId) {
      throw new ApiError(404, "Submission result is unavailable.");
    }
    return result;
  },
};
