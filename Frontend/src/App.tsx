import { BrowserRouter, Routes, Route, Navigate } from "react-router-dom";
import { ThemeProvider } from "@/components/theme-provider";
import { TooltipProvider } from "@/components/ui/tooltip";
import { AuthProvider, useAuth } from "@/features/auth/auth-context";
import { GuestRoute, StudentRoute, InstructorRoute, AdminRoute } from "@/router";

import { LoginPage } from "@/features/auth/login-page";

import { StudentLayout } from "@/shared/layouts/student-layout";
import { InstructorLayout } from "@/shared/layouts/instructor-layout";
import { AdminLayout } from "@/shared/layouts/admin-layout";

import { StudentDashboard } from "@/features/dashboard/pages/student-dashboard";
import { InstructorDashboard } from "@/features/dashboard/pages/instructor-dashboard";
import { AdminDashboard, AdminUnavailable } from "@/features/admin/pages/admin-dashboard";
import { AdminCourseCatalog } from "@/features/admin/pages/admin-course-catalog";

import { StudentCourses } from "@/features/courses/pages/student-courses";
import { CourseWorkspace } from "@/features/courses/pages/course-workspace";
import { ProblemList } from "@/features/courses/pages/problem-list";
import { ProblemSolution } from "@/features/courses/pages/problem-solution";
import { InstructorCourses } from "@/features/courses/pages/instructor-courses";
import { InstructorCourseDetail } from "@/features/courses/pages/instructor-course-detail";
import { InstructorSubmissions } from "@/features/courses/pages/instructor-submissions";
import { InstructorCodingProblems } from "@/features/courses/pages/instructor-coding-problems";
import { InstructorCodingEditor } from "@/features/courses/pages/instructor-coding-editor";

import { StudentAssignments } from "@/features/assignments/pages/student-assignments";
import { StudentAssignmentDetailPage } from "@/features/assignments/pages/student-assignment-detail";
import { StudentAssessments } from "@/features/assessments/pages/student-assessments";
import { AssessmentDetailPage } from "@/features/assessments/pages/assessment-detail";
import { AssessmentAttemptWorkspace } from "@/features/assessments/pages/assessment-attempt-workspace";
import { AssessmentResultPage } from "@/features/assessments/pages/assessment-result";
import { StudentActivity } from "@/features/activity/pages/student-activity";
import { StudentExplore } from "@/features/explore/pages/student-explore";

import { InstructorAssessments } from "@/features/assessments/pages/instructor-assessments";
import { InstructorAssessmentManage } from "@/features/assessments/pages/instructor-assessment-manage";
import { InstructorAssessmentEditor } from "@/features/assessments/pages/instructor-assessment-editor";
import { InstructorAttemptReview } from "@/features/assessments/pages/instructor-attempt-review";
import { QuestionBankList } from "@/features/assessments/pages/question-bank-list";
import { QuestionBankDetail } from "@/features/assessments/pages/question-bank-detail";

import { DepartmentManagement } from "@/features/admin/pages/department-management";
import { UserManagement } from "@/features/admin/pages/user-management";
import { AdminAuditLog } from "@/features/admin/pages/admin-audit-log";

function RootRedirect() {
  const { user, isAuthenticated } = useAuth();
  if (!isAuthenticated) return <Navigate to="/login" replace />;
  const redirectPath = user?.role === "student" ? "/student" : user?.role === "instructor" ? "/instructor" : "/admin";
  return <Navigate to={redirectPath} replace />;
}

function App() {
  return (
    <ThemeProvider>
      <TooltipProvider>
        <BrowserRouter>
          <AuthProvider>
            <Routes>
              <Route path="/" element={<RootRedirect />} />
              <Route element={<GuestRoute />}>
                <Route path="/login" element={<LoginPage />} />
              </Route>
              <Route element={<StudentRoute />}>
                <Route path="/student" element={<StudentLayout />}>
                  <Route index element={<StudentDashboard />} />
                  <Route path="activity" element={<StudentActivity />} />
                  <Route path="courses" element={<StudentCourses />} />
                  <Route path="courses/:courseId" element={<CourseWorkspace />} />
                  <Route path="courses/:courseId/problems" element={<ProblemList />} />
                  <Route path="courses/:courseId/problems/:activityId" element={<ProblemSolution />} />
                  <Route path="assignments" element={<StudentAssignments />} />
                  <Route path="assignments/:assignmentId" element={<StudentAssignmentDetailPage />} />
                  <Route path="assessments" element={<StudentAssessments />} />
                  <Route path="assessments/:activityId" element={<AssessmentDetailPage />} />
                  <Route path="assessments/:activityId/attempts/:attemptId" element={<AssessmentAttemptWorkspace />} />
                  <Route path="assessments/:activityId/results/:attemptId" element={<AssessmentResultPage />} />
                  <Route path="explore" element={<StudentExplore />} />
                </Route>
              </Route>
              <Route element={<InstructorRoute />}>
                <Route path="/instructor" element={<InstructorLayout />}>
                  <Route index element={<InstructorDashboard />} />
                  <Route path="courses" element={<InstructorCourses />} />
                  <Route path="courses/:courseId" element={<InstructorCourseDetail />} />
                  <Route path="submissions" element={<InstructorSubmissions />} />
                  <Route path="assessments" element={<InstructorAssessments />} />
                  <Route path="assessments/manage/:activityId" element={<InstructorAssessmentEditor />} />
                  <Route path="assessments/:assessmentId" element={<InstructorAssessmentManage />} />
                  <Route path="assessments/:assessmentId/attempts/:attemptId" element={<InstructorAttemptReview />} />
                  <Route path="question-banks" element={<QuestionBankList />} />
                  <Route path="question-banks/:bankId" element={<QuestionBankDetail />} />
                  <Route path="coding-problems" element={<InstructorCodingProblems />} />
                  <Route path="coding-problems/manage/:activityId" element={<InstructorCodingEditor />} />
                </Route>
              </Route>
              <Route element={<AdminRoute />}>
                <Route path="/admin" element={<AdminLayout />}>
                  <Route index element={<AdminDashboard />} />
                  <Route path="users" element={<UserManagement />} />
                  <Route path="departments" element={<DepartmentManagement />} />
                  <Route path="courses" element={<AdminCourseCatalog />} />
                  <Route path="reports" element={<AdminUnavailable title="Reports" />} />
                  <Route path="audit" element={<AdminAuditLog />} />
                  <Route path="settings" element={<AdminUnavailable title="Settings" />} />
                </Route>
              </Route>
              <Route path="*" element={<Navigate to="/" replace />} />
            </Routes>
          </AuthProvider>
        </BrowserRouter>
      </TooltipProvider>
    </ThemeProvider>
  );
}

export default App;
