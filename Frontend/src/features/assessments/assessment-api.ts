import { api } from "@/lib/api-client";
import type { Assessment, Question, AssessmentAttempt, AttemptAnswer } from "@/types";

// ── DTOs ──────────────────────────────────────────────────────────────────────

export interface AssessmentDto {
  id: string;
  moduleId?: string;
  courseId?: string;
  title: string;
  description?: string;
  duration: number;
  passingScore?: number;
  maxAttempts: number;
  dueDate: string;
  availableFrom?: string;
  availableTo?: string;
  shuffleQuestions?: boolean;
  shuffleAnswers?: boolean;
  resultVisibility?: string;
  status?: string;
  totalPoints?: number;
}

export interface AssessmentInfoDto {
  description: string | null;
  timeLimitMinutes: number | null;
  maxAttempts: number;
  availableFrom: string | null;
  availableUntil: string | null;
  showResults: boolean;
}

export interface AssessmentResourceInfoDto {
  id: string;
  type: number | string;
  title: string;
  orderIndex: number;
  availableFrom: string | null;
  availableUntil: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface AssessmentDetailDto {
  activityInfo: AssessmentResourceInfoDto;
  info: AssessmentInfoDto;
  attemptsUsed: number;
  questionCount: number;
  latestAttemptStatus: string | null;
  latestAttemptSqid: string | null;
  participationUnavailableReason: string | null;
  passwordRequired: boolean;
  latestCompletedAttemptSqid: string | null;
}

export interface AssessmentListDto {
  activityInfo: AssessmentResourceInfoDto;
  info: AssessmentInfoDto;
  questionCount: number;
  attemptsUsed: number;
  bestScore?: number;
  bestMaxScore?: number;
  latestAttemptStatus: string | null;
  latestAttemptSqid: string | null;
  participationUnavailableReason: string | null;
  passwordRequired: boolean;
  latestCompletedAttemptSqid: string | null;
}

export interface AssessmentAttemptStartDto {
  assessmentAttemptSqid: string;
  startedAt: string;
  submittedAt: string | null;
  expiresAt: string | null;
  serverNow: string;
  attemptNumber: number;
  status: string;
}

export interface AssessmentAttemptQuestionDto {
  attemptQuestionSqid: string;
  questionType: "MultipleChoice" | "MultipleSelect" | "ShortAnswer" | "TrueFalse";
  text: string;
  questionData: {
    options?: { id: string; text: string }[];
  };
  orderIndex: number;
  points: number;
  answerData: AttemptAnswerData | null;
  answeredAt: string | null;
  isFlagged: boolean;
}

type AttemptAnswerData = { selectedOptionId: string } | { selectedOptionIds: string[] } | { text: string } | { value: boolean };
export type AttemptAnswerValue = string | string[];
export type AcknowledgedAnswer = { value: AttemptAnswerValue; answeredAt: string | null };

export interface AssessmentAttemptDetailDto extends AssessmentAttemptStartDto {
  questions: AssessmentAttemptQuestionDto[];
  result?: {
    correctCount: number;
    questionCount: number;
    earnedPoints: number;
    availablePoints: number;
    scoreOutOfTen: number;
  };
}

export interface QuestionDto {
  id: string;
  bankId?: string;
  type: string;
  title: string;
  text: string;
  points: number;
  difficulty: string;
  options?: { id: string; text: string; isCorrect: boolean }[];
  correctAnswer?: string;
  acceptedAnswers?: string[];
  explanation?: string;
  problemId?: string;
  language?: string;
  tags?: string[];
}

export interface AssessmentWithQuestionsDto {
  assessment: AssessmentDto;
  questions: QuestionDto[];
  course?: { id: string; code: string; title: string };
}

export interface AttemptDto {
  id: string;
  assessmentId: string;
  studentId: string;
  attemptNumber: number;
  status: string;
  answers: AttemptAnswer[];
  score: number | null;
  maxScore: number;
  startedAt: string;
  submittedAt: string | null;
  timeSpent?: number;
}

export interface StudentAssessmentSummaryDto {
  assessment: AssessmentDto;
  course?: { id: string; code: string; title: string };
  status: string;
  bestScore: number | null;
  bestMaxScore: number;
  attemptsUsed: number;
  latestCompletedAttemptSqid: string | null;
  passwordRequired: boolean;
  canRetake: boolean;
  questionCount: number;
}

// ── Mappers ───────────────────────────────────────────────────────────────────

function mapAssessment(dto: AssessmentDto): Assessment {
  return {
    id: dto.id,
    moduleId: dto.moduleId ?? "",
    title: dto.title,
    description: dto.description,
    duration: dto.duration,
    passingScore: dto.passingScore ?? 0,
    maxAttempts: dto.maxAttempts,
    dueDate: dto.dueDate,
    availableFrom: dto.availableFrom,
    availableTo: dto.availableTo,
    shuffleQuestions: dto.shuffleQuestions,
    shuffleAnswers: dto.shuffleAnswers,
    resultVisibility: dto.resultVisibility as Assessment["resultVisibility"],
    status: dto.status as Assessment["status"],
    totalPoints: dto.totalPoints,
  };
}

function mapBackendAssessment(dto: AssessmentDetailDto | AssessmentListDto): AssessmentDto {
  return {
    id: dto.activityInfo.id,
    title: dto.activityInfo.title,
    description: dto.info.description ?? undefined,
    duration: dto.info.timeLimitMinutes ?? 0,
    maxAttempts: dto.info.maxAttempts,
    dueDate: dto.info.availableUntil ?? "",
    availableFrom: dto.info.availableFrom ?? undefined,
    availableTo: dto.info.availableUntil ?? undefined,
    status: "published",
  };
}

function getAvailabilityStatus(dto: AssessmentListDto): string {
  const latestStatus = dto.latestAttemptStatus?.toLowerCase();
  if (latestStatus === "inprogress") return "in-progress";
  if (latestStatus === "submitted" || latestStatus === "graded" || latestStatus === "expired") return "completed";
  if (dto.participationUnavailableReason) return "unavailable";
  const now = Date.now();
  if (dto.info.availableFrom && now < new Date(dto.info.availableFrom).getTime()) return "upcoming";
  if (dto.info.availableUntil && now >= new Date(dto.info.availableUntil).getTime()) return "overdue";
  return "available";
}

function mapQuestion(dto: QuestionDto): Question {
  return {
    id: dto.id,
    bankId: dto.bankId ?? "",
    type: dto.type as Question["type"],
    title: dto.title,
    text: dto.text,
    points: dto.points,
    difficulty: dto.difficulty as Question["difficulty"],
    options: dto.options,
    correctAnswer: dto.correctAnswer,
    acceptedAnswers: dto.acceptedAnswers,
    explanation: dto.explanation,
    problemId: dto.problemId,
    language: dto.language as Question["language"],
    tags: dto.tags,
  };
}

const attemptQuestionTypes = {
  MultipleChoice: "multiple-choice",
  MultipleSelect: "multiple-select",
  ShortAnswer: "short-answer",
  TrueFalse: "true-false",
} as const;

function mapAttemptQuestion(dto: AssessmentAttemptQuestionDto): Question {
  return {
    id: dto.attemptQuestionSqid,
    bankId: "",
    type: attemptQuestionTypes[dto.questionType],
    title: `Question ${dto.orderIndex + 1}`,
    text: dto.text,
    points: dto.points,
    difficulty: "medium",
    options: dto.questionData.options?.map((option) => ({ ...option, isCorrect: false })),
  };
}

function readAttemptAnswer(data: AttemptAnswerData | null, type: AssessmentAttemptQuestionDto["questionType"]): AttemptAnswerValue {
  if (data === null) return type === "MultipleSelect" ? [] : "";
  if ("value" in data) return data.value ? "true" : "false";
  if ("selectedOptionIds" in data) return data.selectedOptionIds;
  return "text" in data ? data.text : data.selectedOptionId;
}

function mapAttemptAnswer(dto: AssessmentAttemptQuestionDto): AcknowledgedAnswer {
  return { value: readAttemptAnswer(dto.answerData, dto.questionType), answeredAt: dto.answeredAt };
}

function mapAttempt(dto: AttemptDto): AssessmentAttempt {
  return {
    id: dto.id,
    assessmentId: dto.assessmentId,
    studentId: dto.studentId,
    attemptNumber: dto.attemptNumber,
    status: dto.status as AssessmentAttempt["status"],
    answers: dto.answers,
    score: dto.score,
    maxScore: dto.maxScore,
    startedAt: dto.startedAt,
    submittedAt: dto.submittedAt,
    timeSpent: dto.timeSpent,
  };
}

// ── API ───────────────────────────────────────────────────────────────────────

export const assessmentApi = {
  // Student: list assessments with status and attempt info
  async getStudentAssessments(): Promise<StudentAssessmentSummaryDto[]> {
    const dtos = await api.get<AssessmentListDto[]>("/api/assessments/");
    return dtos.map((dto) => {
      const status = getAvailabilityStatus(dto);
      const now = Date.now();
      return {
        assessment: mapBackendAssessment(dto),
        status,
        bestScore: dto.bestScore ?? null,
        bestMaxScore: dto.bestMaxScore ?? 0,
        attemptsUsed: dto.attemptsUsed,
        questionCount: dto.questionCount,
        latestCompletedAttemptSqid: dto.latestCompletedAttemptSqid,
        passwordRequired: dto.passwordRequired,
        canRetake: status === "completed" && dto.attemptsUsed < dto.info.maxAttempts &&
          !dto.participationUnavailableReason &&
          (!dto.info.availableFrom || now >= Date.parse(dto.info.availableFrom)) &&
          (!dto.info.availableUntil || now < Date.parse(dto.info.availableUntil)),
      };
    });
  },

  // Student: get assessment discovery/detail data
  async getAssessmentDetail(activityId: string): Promise<AssessmentDetailDto> {
    return api.get<AssessmentDetailDto>(`/api/assessments/${activityId}`);
  },

  // Student: start an attempt. A retake acknowledges the previous result.
  async startAssessment(activityId: string, request: { password?: string; previousAttemptSqid?: string }): Promise<AssessmentAttemptStartDto> {
    return api.post<AssessmentAttemptStartDto>(`/api/assessments/${activityId}/start`, request);
  },

  // Student: read the persisted attempt state for the current student
  async getAttempt(activityId: string, attemptId: string): Promise<AssessmentAttemptDetailDto> {
    return api.get<AssessmentAttemptDetailDto>(`/api/assessments/${activityId}/attempt/${attemptId}`);
  },

  // Student: persist one answer without submitting the assessment
  async saveAttemptAnswer(
    activityId: string,
    attemptId: string,
    question: AssessmentAttemptQuestionDto,
    value: AttemptAnswerValue,
    expectedAnsweredAt: string | null,
  ): Promise<AcknowledgedAnswer> {
    if (question.questionType === "TrueFalse" && value !== "true" && value !== "false") {
      throw new Error("Choose True or False.");
    }
    const answerData = question.questionType === "TrueFalse" ? { value: value === "true" } :
      Array.isArray(value) ? { selectedOptionIds: value } :
      question.questionType === "ShortAnswer" ? { text: value } : { selectedOptionId: value };
    const saved = await api.post<AttemptAnswerData & { answeredAt: string }>(
      `/api/assessments/${activityId}/attempt/${attemptId}/question/${question.attemptQuestionSqid}/answer`,
      { answerData, expectedAnsweredAt },
    );
    return { value: readAttemptAnswer(saved, question.questionType), answeredAt: saved.answeredAt };
  },

  async setAttemptQuestionFlag(activityId: string, attemptId: string, questionId: string, isFlagged: boolean) {
    return api.post<{ isFlagged: boolean }>(
      `/api/assessments/${activityId}/attempt/${attemptId}/question/${questionId}/flag`,
      { isFlagged },
    );
  },

  // Student: finalize and grade the current attempt
  async submitAttempt(activityId: string, attemptId: string): Promise<AssessmentAttemptDetailDto> {
    return api.post<AssessmentAttemptDetailDto>(
      `/api/assessments/${activityId}/attempt/${attemptId}/submit`,
    );
  },

  // Student: get assessment with questions for taking the test
  async getAssessmentForTaking(assessmentId: string): Promise<AssessmentWithQuestionsDto> {
    return api.get<AssessmentWithQuestionsDto>(`/api/assessments/${assessmentId}/take`);
  },

  // Student: submit assessment answers
  async submitAssessment(assessmentId: string, answers: Record<string, string | string[]>): Promise<AttemptDto> {
    const answerList: AttemptAnswer[] = Object.entries(answers).map(([questionId, value]) => ({
      questionId,
      value,
    }));
    const dto = await api.post<AttemptDto>(`/api/assessments/${assessmentId}/submit`, { answers: answerList });
    return mapAttempt(dto);
  },

  // Student: get attempt results
  async getAttemptResults(assessmentId: string, attemptId: string): Promise<AttemptDto> {
    const dto = await api.get<AttemptDto>(`/api/assessments/${assessmentId}/attempts/${attemptId}`);
    return mapAttempt(dto);
  },

  // Instructor: list assessments for a course or all
  async getInstructorAssessments(): Promise<Assessment[]> {
    const dtos = await api.get<AssessmentDto[]>("/api/instructor/assessments");
    return dtos.map(mapAssessment);
  },

  // Instructor: get assessment details with questions
  async getInstructorAssessmentDetail(assessmentId: string): Promise<AssessmentWithQuestionsDto> {
    return api.get<AssessmentWithQuestionsDto>(`/api/instructor/assessments/${assessmentId}`);
  },

  // Instructor: get attempts for an assessment
  async getAttemptList(assessmentId: string): Promise<AttemptDto[]> {
    return api.get<AttemptDto[]>(`/api/instructor/assessments/${assessmentId}/attempts`);
  },

  // Instructor: get a specific attempt for review
  async getInstructorAttempt(assessmentId: string, attemptId: string): Promise<AttemptDto> {
    return api.get<AttemptDto>(`/api/instructor/assessments/${assessmentId}/attempts/${attemptId}`);
  },

  // Instructor: get assessment summary list with stats
  async getInstructorAssessmentSummaries(): Promise<InstructorAssessmentSummaryDto[]> {
    return api.get<InstructorAssessmentSummaryDto[]>("/api/instructor/assessments/summaries");
  },

  // Maps for convenience
  mapAssessment,
  mapQuestion,
  mapAttemptQuestion,
  mapAttemptAnswer,
  mapBackendAssessment,
};

export interface InstructorAssessmentSummaryDto {
  assessment: AssessmentDto;
  questionCount: number;
  totalPoints: number;
  attemptCount: number;
  needsGrading: number;
}
