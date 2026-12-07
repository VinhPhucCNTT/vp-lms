import { api } from "@/lib/api-client";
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
}

export const judgeApi = {
  async getCourseProblems(_courseId: string): Promise<Problem[]> {
    // Course-level problem listing is not part of the current backend API.
    return [];
  },

  getProblem(activityId: string): Promise<StudentCodingProblem> {
    return api.get<StudentCodingProblem>(`/api/coding-problems/${encodeURIComponent(activityId)}`);
  },
};
