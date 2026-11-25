# VP-LMS frontend map

Source commit `c74b80dade85ce91fbf8aa321fd3ab9a41511aed` · Documentation date 2026-11-26

`Frontend/src/App.tsx` defines the route tree. `src/router/index.tsx` guards guest and role routes, and `src/shared/layouts/` provides role navigation. Page and adapter paths below are relative to `Frontend/src/features/`. API-backed means the page calls a mapped API operation for its main flow. It indicates source wiring. Prior manual verification is noted separately.

| Route | Page and adapter | Integration |
| --- | --- | --- |
| `/login` | `auth/login-page.tsx`, `auth/auth-context.tsx` | API-backed via `/api/auth`. Root redirects by auth state and role. |
| `/student` | `dashboard/pages/student-dashboard.tsx`, `courses/api/course-api.ts` | API-backed enrolled-course data. |
| `/student/explore`, `/student/courses` | `explore/pages/student-explore.tsx`, `courses/pages/student-courses.tsx`, `courses/api/course-api.ts` | API-backed discovery, enrollment and paginated My Courses. My Courses links to the workspace. |
| `/student/courses/:courseId` | `courses/pages/course-workspace.tsx`, `courses/api/course-api.ts` | API-backed read-only course metadata, modules and activity metadata. Lesson content, participation and progress are deferred. The file also contains legacy mock workspace code. |
| `/student/assignments[/:assignmentId]` | `assignments/pages/student-assignments.tsx`, `student-assignment-detail.tsx`, `assignments/api/assignment-api.ts` | API-backed list, detail, own submission, upload, submit and download. |
| `/student/activity` | `activity/pages/student-activity.tsx`, `assignments/api/assignment-api.ts` | Integration gap. Calls `GET /api/activity`. The activity group has no list route. |
| `/student/courses/:courseId/problems[/:problemId]` | `courses/pages/problem-list.tsx`, `problem-solution.tsx`, `courses/api/judge-api.ts` | Partial. Detail and submission call the API. Course list and history return empty arrays. Run delegates to Submit and polling has a status mismatch. |
| `/student/assessments`, `/student/assessments/:assessmentId`, and its `attempts/:attemptId`, `results/:attemptId` children | `assessments/pages/student-assessments.tsx`, `assessment-detail.tsx`, `assessment-attempt-workspace.tsx`, `assessment-result.tsx`, `assessments/assessment-api.ts` | Partial. List, detail, start, attempt, answer and submit have corresponding backend routes. Legacy adapter calls and mock question renderer data also exist. Full flow remains unverified in this review. |
| `/instructor` | `dashboard/pages/instructor-dashboard.tsx`, `courses/api/instructor-api.ts` | Partial. Stats and pending assignment submissions use mapped routes. Recent courses calls a missing route. |
| `/instructor/courses[/:courseId]` | `courses/pages/instructor-courses.tsx`, `instructor-course-detail.tsx`, `courses/api/course-api.ts` | API-backed listing, create and detail reads. Partial editing integration. The update adapter sends PUT where the API maps PATCH. |
| `/instructor/submissions` | `courses/pages/instructor-submissions.tsx`, `courses/api/instructor-api.ts` | Partial. List calls the backend with a stale response shape at the page boundary. The page's grade action calls a missing `/api/instructor/submissions/…/grade` route. The backend maps grading under `/api/assignment-submission`. |
| `/instructor/assessments` | `assessments/pages/instructor-assessments.tsx`, `assessments/assessment-api.ts` | Integration gap. The expected `/api/instructor/assessments` family is absent from the API route registration. |
| `/instructor/assessments/:assessmentId` and its `attempts/:attemptId` child, `/instructor/question-banks[/:bankId]` | `assessments/pages/instructor-assessment-manage.tsx`, `instructor-attempt-review.tsx`, `question-bank-list.tsx`, `question-bank-detail.tsx` | Mock-backed via `src/shared/data/`. Question-bank endpoint source exists but is not registered in `Backend/Backend.Api/Program.cs`. |
| `/instructor/coding-problems` | `courses/pages/instructor-coding-problems.tsx`, `courses/api/course-api.ts`, `judge-api.ts` | Partial. Uses the instructor course adapter and the empty course problem listing adapter. |
| `/admin`, `/admin/reports` | `admin/pages/admin-dashboard.tsx`, `admin-reports.tsx`, `admin/admin-api.ts` | Integration gap. The backend has no matching `/api/admin` API group for stats, reporting or audit. |
| `/admin/users` | `admin/pages/user-management.tsx`, `admin/user-api.ts` | Integration gap. The page calls methods missing from that adapter, which only exposes self-update. Backend user operations live under `/api/user`. |
| `/admin/audit`, `/admin/courses`, `/admin/settings` | `admin/pages/admin-audit-log.tsx`, `admin-dashboard.tsx` | Audit uses inline mock data. Courses and settings are placeholders that route to the dashboard. |

Instructor announcements and gradebook page files exist under `courses/pages/` but have no routes in `App.tsx`. Their adapter targets have no corresponding mappings. For backend comparisons, see `Backend/Backend.Api/Program.cs` and `Endpoints/`.

[PROJECT_STATUS.md](../../PROJECT_STATUS.md) records prior manual verification for student assignments, enrollment and workspace browsing, plus the existing TypeScript diagnostic baseline and duplicate workspace requests observed in development. This map was checked against source and route registrations. Browser interaction, frontend build and TypeScript diagnostics were outside this documentation review.
