import type { DepartmentSummary } from "@/features/departments/department-api";
import { z } from "zod";
import { api } from "@/lib/api-client";
import { NonNegativeInteger, PaginatedResponse } from "@/shared/types";
import { ActivityResponse } from "@/features/activity/activity-api";

// Backend DTOs — these match the ASP.NET Core API response shapes.
// IDs are Sqid-encoded strings and should be treated as opaque.

type MutationContext = { signal: AbortSignal; expectedSessionId: string };

//// COURSE

// REQUESTS

export const courseQuerySchema = z.object({
    pageNumber: z.number().int().min(1),
    pageSize: z.number().int().min(1),
    title: z.string().nullable(),
    description: z.string().nullable(),
    enrollmentOpen: z.boolean().nullable()
});
export type CourseQueryRequest = z.infer<typeof courseQuerySchema>;

export const courseCreateSchema = z.object({
    title: z.string().trim().min(1, "Enter a course title.").max(200, "Use at most 200 characters."),
    description: z.string().max(10_000, "Use at most 10,000 characters."),
    departmentId: z.string().nullable().optional(),
});
export type CourseCreateRequest = z.infer<typeof courseCreateSchema>;
export type CoursePatchRequest = Partial<CourseCreateRequest & { enrollmentOpen: boolean }>;

function toCourseFormData(data: CoursePatchRequest): FormData {
    const form = new FormData();
    if (data.title !== undefined) form.set("title", data.title);
    if (data.description !== undefined) form.set("description", data.description);
    if (data.departmentId !== undefined) form.set("departmentId", data.departmentId ?? "");
    if (data.enrollmentOpen !== undefined) form.set("enrollmentOpen", String(data.enrollmentOpen));
    return form;
}

// RESPONSES

export interface CourseResponse {
    id: string,
    creatorId: string,
    title: string,
    description: string,
    backgroundFileId?: string
}

export interface CourseSetResponse {
    id: string;
    instructorId: string;
    title: string;
    description: string | null;
    department: DepartmentSummary | null;
    isPublished: boolean;
    enrollmentOpen: boolean;
    backgroundFileId: string | null;
}

export interface CourseRecentResponse {
    courseId: string,
    courseName: string,
    backgroundFileId: string,
}

export interface CourseDetailResponse {
    id: string,
    instructorId: string,
    instructorFirstName: string,
    instructorLastName: string,
    backgroundFileId: string | null,
    title: string,
    description: string | null,
    department: DepartmentSummary | null,
    enrollmentCount: number,
    enrollmentOpen: boolean
}

export interface CourseProgress {
    completed: NonNegativeInteger<number>,
    total: NonNegativeInteger<number>
}

export type StudentCourseResponse =
    | { info: CourseDetailResponse; progress: CourseProgress; unavailable?: never }
    | { unavailable: { id: string }; info?: never; progress?: never };

export interface InstructorCourseResponse {
    info: CourseDetailResponse,
    isPublished: boolean
}

export interface ExploreCourseResponse {
    featured: CourseDetailResponse[],
    byDepartment: Record<string, CourseDetailResponse[]>,
    recent: CourseDetailResponse[],
    withoutDepartment: CourseDetailResponse[]
}

export interface EnrollmentResponse {
    id: string,
    courseId: string,
    userId: string,
    role: number | string
}

//// MODULE

// REQUESTS

export const moduleSetSchema = z.object({
    title: z.string(),
    description: z.string().nullable(),
    orderIndex: z.number().int(),
    isPublished: z.boolean()
});
export type ModuleSetRequest = z.infer<typeof moduleSetSchema>;

// RESPONSES

export interface ModuleResponse {
    id: string,
    title: string,
    description: string | null,
    orderIndex: number
}

export interface ModuleSetResponse {
    id: string,
    title: string,
    description?: string,
    orderIndex: NonNegativeInteger<number>
    isPublished?: boolean
}

// //// VIEW MODELS (Defined in ../types)
//
// function mapCourseDetail(courseDto: CourseDetailResponse, moduleDto: ModuleResponse, activitiesDto: ActivityResponse): Course {
//   return {
//     id: dto.id,
//     title: dto.title,
//     description: dto.description ?? "",
//     instructorId: dto.creatorId,
//     enrolledCount: dto.enrollmentCount,
//     startDate: "",
//     endDate: "",
//     createdAt: "",
//     department: undefined,
//     credits: undefined,
//     level: undefined,
//     semester: undefined,
//     tags: undefined,
//     featured: undefined,
//   };
// }
//
// API

export const courseApi = {
    async getCourseMetadata(courseId: string): Promise<CourseDetailResponse> {
        return api.get<CourseDetailResponse>(`/api/course/${courseId}`);
    },

    async getCourseModules(courseId: string, pageNumber = 1, pageSize = 10, signal?: AbortSignal): Promise<PaginatedResponse<ModuleResponse>> {
        const params = new URLSearchParams({ pageNumber: String(pageNumber), pageSize: String(pageSize) });
        return api.get<PaginatedResponse<ModuleResponse>>(`/api/course/${encodeURIComponent(courseId)}/modules?${params}`, { signal });
    },

    async getModuleActivities(moduleId: string, pageNumber = 1, pageSize = 10): Promise<PaginatedResponse<ActivityResponse>> {
        const params = new URLSearchParams({ pageNumber: String(pageNumber), pageSize: String(pageSize) });
        return api.get<PaginatedResponse<ActivityResponse>>(`/api/module/${moduleId}/activities?${params}`);
    },

    // Student: list enrolled courses
    async getEnrolledCourses(pageNumber = 1, pageSize = 9): Promise<PaginatedResponse<StudentCourseResponse>> {
        const params = new URLSearchParams({
            pageNumber: pageNumber.toString(),
            pageSize: pageSize.toString()
        });
        const response = await api.get<PaginatedResponse<StudentCourseResponse>>(`/api/course/student?${params}`);
        return response;
    },

    // Student: list all published courses (explore)
    async getPublishedCourses(): Promise<ExploreCourseResponse> {
        const response = await api.get<ExploreCourseResponse>("/api/course/explore");
        return response;
    },

    async getCurrentEnrollments(): Promise<EnrollmentResponse[]> {
        return api.get<EnrollmentResponse[]>("/api/enrollment/user");
    },

    async getInstructorCourses(pageNumber = 1, pageSize = 10, title = "", isPublished?: boolean, signal?: AbortSignal, expectedSessionId?: string) {
        const params = new URLSearchParams({ pageNumber: String(pageNumber), pageSize: String(pageSize) });
        if (title) params.set("title", title);
        if (isPublished !== undefined) params.set("isPublished", String(isPublished));
        return api.get<PaginatedResponse<InstructorCourseResponse>>(`/api/course/instructor?${params}`, { signal, expectedSessionId });
    },

    async getOwnedCourse(courseId: string, signal?: AbortSignal, expectedSessionId?: string) {
        return api.get<CourseSetResponse>(`/api/course/instructor/${encodeURIComponent(courseId)}`, { signal, expectedSessionId });
    },

    // Enroll in a course
    async enroll(courseId: string): Promise<EnrollmentResponse> {
        return api.post<EnrollmentResponse>(`/api/enrollment/enroll/${courseId}`);
    },

    // Unenroll from a course
    async unenroll(courseId: string): Promise<void> {
        await api.post(`/api/enrollment/unenroll/${courseId}`);
    },

    async createCourse(data: CourseCreateRequest, context: MutationContext): Promise<CourseSetResponse> {
        const course = await api.post<CourseSetResponse>("/api/course", toCourseFormData(data), context);
        if (typeof course?.id !== "string" || course.id.length === 0) {
            throw new Error("The course identity could not be confirmed.");
        }
        return course;
    },

    async updateCourse(courseId: string, data: CoursePatchRequest, context: MutationContext): Promise<CourseSetResponse> {
        return api.patch<CourseSetResponse>(`/api/course/${encodeURIComponent(courseId)}`, toCourseFormData(data), context);
    },

    async setPublication(courseId: string, published: boolean, context: MutationContext): Promise<CourseSetResponse> {
        const action = published ? "publish" : "unpublish";
        return api.post<CourseSetResponse>(`/api/course/${encodeURIComponent(courseId)}/${action}`, undefined, context);
    },
};
