import { z } from "zod";
import { api, getToken } from "@/lib/api-client";

//// REQUESTS

export const submissionRequestSchema = z.object({
    submissionText: z.string().nullable()
});
export type SubmissionRequest = z.infer<typeof submissionRequestSchema>;

export const assignmentGradeRequestSchema = z.object({
    score: z.number(),
    feedbackText: z.string().nullable()
});
export type AssignmentGradeRequest = z.infer<typeof assignmentGradeRequestSchema>;

//// RESPONSES

// NOTE: MOVE AFTER
export interface FileResponse {
    id: string,
    userId: string,
    originalFileName: string,
    contentType: string,
    sizeInBytes: number,
    sha256Hash: string
}

export interface SubmissionResponse {
    assignmentId: string,
    submissionId: string,
    userId: string
}

export interface SubmissionDetailResponse {
    assignmentId: string,
    userId: string,
    submissionText?: string,
    submittedOn?: string,
    status: string,
    score?: number,
    feedbackText?: string,
    files: FileResponse[]
}

export interface AssignmentGradeResponse {
    id: string,
    submissionId: string,
    graderId: string,
    score: number,
    feedbackText?: string
}

export interface InstructorStatsResponse {
    totalStudents: number;
    coursesPublished: number;
    coursesTotal: number;
    pendingAssignments: number;
    pendingSubmissions: number;
    gradedThisWeek: number;
}

export interface AnnouncementDto {
  id: string;
  title: string;
  content: string;
  courseId: string;
  courseCode?: string;
  isPinned: boolean;
  createdAt: string;
}

export interface GradebookStudentDto {
  studentId: string;
  studentName: string;
  email: string;
  assignments: { title: string; score: number; maxScore: number }[];
  assessments: { title: string; score: number; maxScore: number }[];
  finalGrade: string;
  percentage: number;
}

export type InstructorSubmissionStatus = "submitted" | "graded";
export type InstructorSubmissionFilter = "all" | InstructorSubmissionStatus;

export interface InstructorSubmissionSummary {
  submissionId: string;
  studentId: string;
  studentName: string;
  courseId: string;
  courseTitle: string;
  moduleId: string;
  activityId: string;
  assignmentId: string;
  assignmentTitle: string;
  submittedOn: string;
  status: InstructorSubmissionStatus;
}

export interface InstructorSubmissionPage {
  pageNumber: number;
  pageSize: number;
  maxCount: number;
  data: InstructorSubmissionSummary[];
}

export interface InstructorSubmissionDetail {
  submission: InstructorSubmissionSummary;
  submissionText: string | null;
  score: number | null;
  feedbackText: string | null;
  files: Pick<FileResponse, "id" | "originalFileName" | "contentType" | "sizeInBytes">[];
}

const gradeListeners = new Set<() => void>();

export function subscribeToAssignmentGrades(listener: () => void) {
    gradeListeners.add(listener);
    return () => { gradeListeners.delete(listener); };
}

export function refreshAssignmentGradeLists(token: string) {
    if (getToken() === token) gradeListeners.forEach((listener) => listener());
}

export const instructorApi = {
    async getStats(): Promise<InstructorStatsResponse> {
        return api.get<InstructorStatsResponse>("/api/dashboard/instructor");
    },

    async getPendingSubmissions(): Promise<InstructorSubmissionSummary[]> {
        return api.get<InstructorSubmissionSummary[]>("/api/assignment-submission/pending/instructor");
    },

    // TODO: Implement
    async getRecentCourses(): Promise<CourseResponse[]> {
      const dtos = await api.get<CourseReponse[]>("/api/courses/recent/instructor");
      return dtos;
    },

    // TODO
    async getAnnouncements(): Promise<AnnouncementDto[]> {
      return api.get<AnnouncementDto[]>("/api/instructor/announcements");
    },

    async createannouncement(data: { title: string; content: string; courseid: string; ispinned: boolean }): promise<announcementdto> {
      return api.post<AnnouncementDto>("/api/instructor/announcements", data);
    },

    async deleteAnnouncement(id: string): Promise<void> {
      await api.delete(`/api/instructor/announcements/${id}`);
    },

    async getGradebook(courseId: string): Promise<GradebookStudentDto[]> {
      return api.get<GradebookStudentDto[]>(`/api/instructor/gradebook/${courseId}`);
    },

    async getAllSubmissions(pageNumber: number, status: InstructorSubmissionFilter): Promise<InstructorSubmissionPage> {
        const query = new URLSearchParams({ pageNumber: String(pageNumber) });
        if (status !== "all") query.set("status", status);
        return api.get<InstructorSubmissionPage>(`/api/assignment-submission/instructor?${query}`);
    },

    async getSubmission(submissionId: string): Promise<InstructorSubmissionDetail> {
        return api.get<InstructorSubmissionDetail>(`/api/assignment-submission/${encodeURIComponent(submissionId)}`);
    },

    saveAssignmentGrade(submissionId: string, request: AssignmentGradeRequest, correct: boolean) {
        const path = `/api/assignment-submission/${encodeURIComponent(submissionId)}/grade`;
        return correct ? api.put<AssignmentGradeResponse>(path, request) : api.post<AssignmentGradeResponse>(path, request);
    },

    downloadSubmissionFile(submissionId: string, fileId: string, signal: AbortSignal): Promise<Blob> {
        return api.getBlob(`/api/assignment-submission/${encodeURIComponent(submissionId)}/files/${encodeURIComponent(fileId)}`, { signal });
    },
};
