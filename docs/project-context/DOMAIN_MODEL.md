# VP-LMS domain model

Source commit `c74b80dade85ce91fbf8aa321fd3ab9a41511aed` · Documentation date 2026-11-26

The persistence model lives in `Backend/Backend.Persistence/Entities/`. EF mappings live in `Data/Configurations/` within that project. Business rules below are scoped to the named implementations.

| Area | Entities and relationships |
| --- | --- |
| Identity and courses | `User` has a global `UserRoles` value (Student, Instructor, Admin), active state and student/instructor profile data. `Course` belongs to an instructor and can be associated with a `Department`. `Enrollment` joins user and course with an `EnrollmentRole` (Student or TA) and optional `TAPermissions`. `RecentCourse` tracks access per user/course. |
| Course structure | `Course` contains ordered `CourseModule` rows, which contain ordered `CourseActivity` rows. Activity metadata includes title, order and publication. `ActivityType` (Lesson, Assignment, Assessment, Problem) identifies the intended subtype. Each content type relates one-to-one to the activity through its own activity FK. The exactly-one subtype check shown in `CourseActivityConfiguration.cs` is commented out. `Comment` belongs to an activity. |
| Assignments | `Assignment` holds submission type (File, Text, Both), timing and submission limits. `AssignmentSubmission` belongs to an assignment and user, has attachment links via `AssignmentFile` to `FileAsset`, and can have an `AssignmentGrade`. A file asset stores file metadata and a relative storage path. |
| Assessments | `QuestionBank` groups `Question` records. `AssessmentQuestion` links an assessment to a question with order. A student's `AssessmentAttempt` contains `AttemptQuestion` and `AttemptAnswer` records. Attempt statuses are InProgress, Submitted, Expired and Graded. Question types include multiple choice/select, true/false, short answer, drag-and-drop, matching, ordering and coding. |
| Coding | `CodingProblem` defines difficulty (Unspecified, Easy, Medium, Hard), limits and test cases. `Compiler`, `CompilerProfile` and `LanguageProfileTemplate` describe language execution settings. `ProblemSubmission` links a user, problem and compiler profile, with related `ProblemTestResult` and `CodeExecutionLog` records. Submission states include Queued, Running, Accepted and answer, compilation, runtime, time-limit and system error outcomes. |
| Progress | `ActivityProgress` is keyed logically by user/activity and stores completion state and timestamp. `RecentCourse` is a separate access record. |

## EF Core conventions and constraints

- The API uses snake_case naming with PostgreSQL. `Data/AppDbContext.cs` discovers Fluent API mappings from the persistence assembly and stamps UTC creation/update timestamps on tracked `BaseEntity` adds and modifications. Mappings explicitly configure table names, lengths, relationships and delete behaviors. Several enums, including user role, enrollment role, activity type and assignment submission type, use string conversion in storage.
- For `ISoftDeletable`, tracked deletes through the context's save methods become updates of `IsDeleted` and `DeletedAt`. The named `SoftDelete` query filter excludes deleted rows of each applicable entity. The context adds an active-row predicate to unique indexes on soft-deletable entities that lack explicit filters. Parent visibility still depends on the relationship and query. For example, workspace reads explicitly check the relevant parents and `RecentCourse` filters out deleted courses.
- Unique indexes cover active user email, instructor/course title, course/module order, course/user enrollment and assignment/user submission. Progress has a unique user/activity pair and recent access has a composite user/course key. Assessment question order, per-student attempt number and test-case order have their own composite uniqueness. Assignment constraints check nonnegative text bounds, minimum at most maximum, and positive file-count limits. See `Data/Configurations/`.

## Implemented rules

- `Services/Courses/CourseService.cs` and `Services/Users/EnrollmentService.cs` separate publication from enrollment availability. Explore shows published courses, including closed ones. Enrollment rejects unpublished, closed, duplicate and own-course requests.
- `Core/Authorization/CourseAuthorization.cs` and the course/module/activity read services allow students with an active enrollment to browse published content, including after enrollment closes. The owning instructor can see draft content. The workspace reads hide deleted content and return 404 for denied resource access. Authorized course detail reads record recent access.
- `Services/Submissions/SubmissionService.cs` checks access to the published assignment through course enrollment, validates text by mode and configured length, and enforces file size and count limits on upload. Both mode permits a text-only or file-only response as well as a combined response. Attachment upload can create a submission record before final submission.
- `Services/Assessments/AssessmentAttemptService.cs` checks publication and attempt limits and scopes attempt reads and writes to the current student. The attempt model supports selected questions and answer persistence. Assessment authoring and the full assessment workflow remain deferred in project status.
- `Services/Courses/ActivityService.cs` reads and writes per-user progress for published activities and preserves the original completion timestamp on repeat completion. The student workspace is metadata-only. Progress authorization was outside the verified workspace read milestone.

Scope: source review of the main model and key service paths. Constraints describe EF mappings. This review did not audit all migrations, delete cascades or resource authorization paths. Service paths above are relative to `Backend/Backend.Api/`.
