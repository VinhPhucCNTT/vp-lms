**PROJECT REQUIREMENTS**

# Project overview

- VP_LMS is an Institutional Learning Management System (that is, an LMS that is intended to be used within a learning institution such as a university) with Coding Judge integration.
- Each deployment is intended to be used by a single institution.
- The system is based on Moodle with user interface inspired by HackerRank.


# Users and roles

- Student: Explore, enroll and participate in course activities.
- Instructor: Create and manage course content, perform scoring on assignments, create test banks for assessments, define coding problems.
- Admin: Manage the system (CRUD operations on various entities) as well as handles creation and management of user accounts.


# Course structure and access

- Departments -> Courses -> Modules -> Activities.
- Students navigate to courses, then modules, then activities.
- Activity types (with brief description):
    + Lesson: Formatted markdown, contain reading materials, can have files (the content can be null if instructor just want to attatch files).
    + Assignment: Where students submits either files, text or both (files and text) to complete the assignment, with file upload restrictions (file types, size, count) and submission start/end date.
    + Assessment: Tests, consists of questions of different types, can also have a start/end date and a password.
    + Coding problem: Similar to LeetCode, each problem has description, requirements, examples, test cases, can also have start and end date.
- Unpublished courses are excluded from discovery.
- Published courses may be open or closed for enrollment.
- Closing enrollment does not revoke existing students' access.
- Students cannot access unpublished modules or activities.
- Course-owning instructors can access their draft content.


# Core functional requirements

## Course management

- Instructor must be able to create and manage the course itself as well as it's content (modules, activities).
- Instructor may optionally set a course password (defer for MVP).
- Students must be able to explore to search for courses available within their institution, enroll in courses (if not closed or deleted) and participate in course content.
- Students must be able to see and track their current progress in a course (can defer for MVP).

## Lessons

- Instructors must be able to create and edit Markdown lesson content.
- Instructors must be optionally be able attatch files (empty lessons can be used to attach files).
- Students must be able to view lesson content and download attatchments.

## Assignments

- Can either require text, files or both (file and text).
- Instructors must be able to create assignments and define restrictions (submission type, file size, count, type, text length,...), as well as optionally assign a start/end date.
- Students must be able to (according to the instructions) submit text, files or both depending on the restrictions.
- Instructors must be able to review submissions and assign grades.
- Students must be able to review grade.

## Assessments and question banks

- Instructors must be able to create assessments, set time limit, assign question banks, optionally set start/end date and password.
- Students must be able to access assessments within constraints (date, password) and perform the standard functionality of an assessment (answer, flag, skip certain questions).
- Time limits are fixed, the end date is the deadline for starting the assessment. (Ex: If an assessment with a time limit of 60m is started with 40m before the end date, the student will still have exactly 60m)

- Baseline question types: multiple choice, multiple select, short text.
- Grading are perform automatically, the type of questions that can be added are therefore are also restricted (short text are case sensitive or insensitive).

- Questions are local to each assessments, they must be either created or cloned from a question bank.
- To create question banks, instructors use a dedicated interface to add questions.
- Questions are grouped, instructors then set the score as well as how many questions to draw from each group (questions within each group are scrambled).

- Student can of course submit at any time before the limit, submission are also done automatically when the timer is up.
- When the student finishes, result must contains correct answers / total, score as aggregate and converted to a scale of 10.
- Whether results are shown at the end can be configured by the instructor.

## Coding problems and Judge worker

- Instructors must be able to specify problem statement, constraints, test cases (visible and hidden) and compiler profile.
- Students must be able to select language (depend on what compiler profile is defined), see if their solution is correct, and any runtime/compile time errors, as well as what test cases was incorrect.
- Baseline programming language support: C/C++ and Python.

- On test case failure:
    + For visible test cases, stdout and runtime errors [^1] must be available.
    + For hidden test cases, will only shows whether the test case was passed [^2].

- For each problem, student submit a complete source program as solution (the solution are sent and stored as text, not a file), and reads from the stdin and send results to stdout.
- Must be able to receive messages from the API (the actual source code is stored in the problem submission entity), execute compile command, run test cases using the run command and stdin, reads from stdout and compare with the test case, stores result back in problem submission.

## Administration

- Admin must be able to create and manage user accounts.
- Admin must be able to create and manage departments.
- Admin must be able to manage courses (including their modules and activities).


# Non-functional requirements

## Security and access control

- Users must authenticate before accessing protected system functionality.
- Users must only be able to perform actions permitted by their roles, ownership, and course enrollment.
- Authorization and input validation must be enforced by the backend rather than relying solely on frontend restrictions.
- User passwords must be securely hashed and must not be stored in plaintext.
- Private submissions, assessment answers, and hidden coding problem test data must be protected from unauthorized access.

## Reliability and data integrity

- Persistent data, including course content, enrollments, submissions, assessment attempts, and grades, must survive application restarts.
- Invalid requests must not leave the system in an inconsistent state.
- Duplicate records must be prevented where uniqueness is required, such as course enrollments.
- Errors must be handled appropriately and communicated to users without exposing sensitive internal information.

## Coding judge safety and reliability

- Student-submitted source code must execute in an isolated environment.
- Code execution must be subject to time, memory, and other appropriate resource limits.
- Executed programs must not have unauthorized access to the host filesystem, network, or other submissions.
- Temporary execution resources must be cleaned up after judging.
- Compilation errors, runtime errors, time-limit violations, and internal judging failures must be handled and reported appropriately.

## Performance

- The system should remain responsive during normal institutional usage.
- Potentially large collections, such as course listings and submission histories, should support pagination.
- Code compilation and execution must be processed asynchronously without blocking normal LMS functionality.

## Usability

- The user interface should be simple, intuitive, and consistent across the system.
- Navigation between courses, modules, and activities should follow a consistent structure.
- Users should receive appropriate feedback for loading, successful operations, validation errors, and failed operations.
- Functional completeness takes priority over visual refinement during MVP development.

## Maintainability and testability

- The frontend, backend API, persistence layer, and judge worker should maintain clear separation of responsibilities.
- API contracts should remain consistent between the frontend and backend.
- Critical business rules, authorization checks, and data persistence behavior should be verifiable through automated regression tests where practical.


# Technical constraints and design decisions

- Backend: ASP.Net, RabbitMQ, Docker.
- Frontend: React, TypeScript, Vite, shadcn/ui.

- Teaching associates: defer for MVP.
- Coding problem: No current plan for supporting more than one source file per problem.
- Question banks: Questions are local to each assessment, and are either created directly or copied over from each bank (as of right now, see expansion plan below).
- Account creation: Currently handled exclusively by the admin.
- Departments: Purely organizational.
- Enrollment: All students can enroll in any published, open course.
- Compiler profile [^3]: Define compilers/interpreters build command and run command (interpreters only define run command).


# MVP acceptance criteria

- Administrator creates student and instructor accounts.

- Instructor creates and publishes a course.
- Instructor creates modules and all four core activity types.

- Student discovers and enrolls in the course.
- Student navigates modules and accesses learning materials.
- Student submits an assignment and instructor grades it.
- Student completes an assessment and receives a result.
- Student submits source code and receives actual judge results.


# Optional features

- A quiz activity type which is a simpler variant of an assessment, ungraded (might be able to reuse the existing assessment entity instead of creating new ones)
- Simple embeddable quiz section inside Lessons.
- Index view for courses: table with tabs that show all modules and activities with search and filter.
- Expansion on the question bank feature:
    + Question bank now have a publish state.
    + When creating assessments, instructors can only select from their own banks, but can clone them from other instructors [^4].
    + Within the assessment creation interface, add a tab for browing and to "clone and add" other instructors question banks.
    + The instructor can then add the question bank from the creation interface (actual design can be worked later, I'm currently thinking of a simple nesting card design).


# Open design decisions

- User creation is currently handled entirely by the admin, but might consider freely allowing student account to be created.
- As of right now, the function signature (for coding judge) are defined as a string column in the coding problem entity, this might need to be changed later.


======================================================================================

[^1]: Non zero return value.

[^2]: I thought about the possibility of the students intentionally throwing runtime errors (since they would have control of the entire source file) to bypass the hidden test cases's no stdout restriction, so runtime error are not included.

[^3]: Was previously defined in the codebase as language profile.

[^4]: Unpublished by default, as for spam prevention, I think I will rely on good faith from the instructor, since making modifications to an existing question bank is a valid action, and I don't think there is a simple way to enforce it, and since this is meant to be used within an institution (where the instructors themselves have a reputation to upkeep) I think this will be fine.
