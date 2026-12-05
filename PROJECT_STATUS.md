# VP-LMS Project Status

## Project overview

VP-LMS is a learning-management application with a React/Vite/TypeScript frontend and a .NET minimal-API backend using EF Core and PostgreSQL. The backend also has file storage, JWT authentication, and an unfinished RabbitMQ/Docker coding-judge worker.

## Current milestone

Milestone 6 (Student Assignment Participation within the Course Workspace) is complete. Both 6A (Assignment Access and Text Participation) and 6B (Secure File and Combined Assignment Participation) passed manual frontend acceptance.

Milestone 7A (Timed Single-Choice Assessment Participation) is implemented and manually accepted.

Milestone 7B (Baseline Question Types and Flags) is implemented and manually accepted.

Milestone 7C.1 (Password-Protected Assessment Participation) is implemented and manually accepted.

Milestone 7C.2 (Grouped Question Selection and Shuffling) is implemented and manually accepted.

Milestone 7D (True/False Participation) is implemented and manually accepted.

Milestone 7 (Student Assessment Participation) is complete within the agreed MVP scope, including request-driven expiry. Instructor assessment functionality remains deferred.

Milestone 8A.1 (Secure Coding Problem Foundation) is accepted. Enrolled students can read published problem details and retrieve their own submissions. Milestone 8A.2 Steps 1 and 2 and Step 3 Gate A are internally accepted. Gate B is implemented for opt-in two-host verification. Ordinary development submission requests still return HTTP 503 after validation without creating a submission.

## Completed and verified

### Student Assignment Submission

**Code-verified**

- Backend API builds successfully.
- Assignment list, detail, file upload, submit, and own-submission endpoints use aligned frontend/backend DTOs.
- File downloads return ASP.NET Core `Results.File` responses with the stored content type and original filename.

**Manually verified**

- Student login; assignment list/detail retrieval; text, file, and combined submissions.
- Submission persistence and restored submitted state after reload.
- Downloading a submitted attachment.

Resolved issue: the download endpoint previously returned HTTP 500 by JSON-wrapping an existing `IResult`; it now returns the file result directly.

### Student Course Discovery and Enrollment

**Code-verified**

- Explore returns only published courses and exposes enrollment availability, instructor names, and enrollment counts.
- Enrollment uses the existing student authorization policy and rejects unpublished, closed, duplicate, and self-enrollment attempts.
- Frontend Explore/My Courses contracts match the structured and paginated backend responses; enrollment uses the authenticated API client.
- At this milestone, Explore and My Courses did not enter the incomplete course workspace.
- Backend and Vite production builds succeed. The full frontend TypeScript check still fails only on pre-existing unrelated errors.

**Manually verified against PostgreSQL**

- Published open/closed courses appear; unpublished courses are excluded from every Explore section.
- Instructor names and open, closed, and already-enrolled states render correctly.
- Enrollment updates immediately, persists after reload, and does not duplicate on double-click.
- My Courses shows new enrollments and paginates correctly beyond nine courses.
- Backend rejects duplicate, closed-course, unpublished-course, and instructor enrollment attempts.
- At this milestone, neither Explore nor My Courses navigated into `/student/courses/:courseId`.

Resolved issue: `GetExploreAsync` and `GetStudentCoursesAsync` initially produced EF Core query-translation errors because ordering/paging was applied outside the projected query. The query parentheses were corrected so projection, ordering, and paging translate and run successfully against PostgreSQL.

### Student Course Access and Read-only Module/Activity Browsing

**Automated verification**

- Backend API and Vite production builds passed.
- All 26 backend tests passed. The suite covers AutoMapper configuration, DTO serialization, paging validation, and direct handler validation. These tests do not exercise PostgreSQL-backed authorization or query execution.
- HTTP smoke checks covered anonymous requests (401), malformed IDs (400), and nonnumeric paging (400).
- The full frontend TypeScript check went from 117 to 103 diagnostics, with no new diagnostics.

**Manually verified against PostgreSQL**

- My Courses opens enrolled courses. The workspace displays correct course metadata, instructor names, published modules, and activity types. Activity selection displays metadata only.
- Breadcrumbs, back navigation, reload, switching courses, and module/activity pagination work. Loading and errors do not flash stale content, including under throttled and blocked requests.
- All three read routes return 200 for an authorized enrolled student. Unenrolled students, students whose enrollment was removed, and unrelated instructors receive 404.
- Publication and deletion restrictions protect courses and modules, and draft or deleted activities stay hidden. Accessible empty courses and modules return 200 with empty collections.
- Existing students retain access when enrollment is closed. The course-owning instructor can read published and draft content.
- Denied course requests do not create or update recent-access records.

Authorization changes cover `GET /api/course/{courseId}`, `GET /api/course/{courseId}/modules`, and `GET /api/module/{moduleId}/activities`. Authorization review of other routes, including module mutations and activity progress, remains deferred.

### PostgreSQL API Integration Testing Foundation

- The existing backend test project now runs the three workspace read routes through the real API host with PostgreSQL, JWT login, and independent test fixtures.
- A fresh dedicated PostgreSQL database successfully applied all seven migrations. The 13 integration cases passed twice, and both runs left zero fixture rows. The 37 database-free tests also passed.
- Coverage includes authorization, publication and deletion rules, pagination, response contracts, and recent-access persistence. Local provisioning and test commands are in `Backend/Backend.Api.Tests/README.md`.

### Student Lesson Content Rendering

**Automated verification**

- The backend API build and Vite production build passed. The frontend TypeScript check reported the same 103 diagnostics as the pre-change baseline.
- All 40 database-free tests and all 23 PostgreSQL integration tests passed. The integration suite used a temporary dedicated test database and left zero fixture rows. Lesson coverage includes Sqid consistency, enrollment and owner access, publication and deletion restrictions, missing and empty content, and the absence of progress or recent-access writes.
- A Markdown renderer smoke check verified formatting and safe links, and confirmed that raw HTML and images were omitted and unsafe URL schemes produced no clickable links.

**Manual frontend verification**

- The richer development Markdown fixture rendered headings, paragraphs, lists, emphasis, code blocks, and ordinary links correctly.
- **Back to activities** and the module breadcrumb returned to the same activity-list page. The **Modules** breadcrumb returned to the module list, and the workspace back button returned to **My Courses**.
- Empty and whitespace-only Markdown showed the empty-content message. HTTP 404 showed the unavailable-content message. Failed requests showed an error, and retry succeeded after the failure was removed.
- Throttled requests did not show stale lesson content after navigation. Non-lesson activities remained metadata-only and issued no lesson requests.

### Milestone 6A — Assignment Access and Text Participation

- Automated verification passed 40 database-free and 51 PostgreSQL integration tests, the backend and Vite builds, and a TypeScript comparison with the same 103 existing diagnostics. Development seed verification covered fresh, upgrade, and repeat runs.
- Manual frontend acceptance covered assignment Markdown and restrictions, text submission and saved-state restoration in both entry points, validation without persisting rejected text, both workspace return controls, and the temporary standalone instruction for attached drafts. It also covered loading and retry, switching activities and courses, lesson rendering, and empty lessons.

### Milestone 6B — Secure File and Combined Assignment Participation

- Implemented shared file participation, authenticated attachment downloads, multipart antiforgery, and serialized submission mutations.
- Automated verification passed 40 database-free tests and 80 PostgreSQL integration tests. The backend Release build passed with zero warnings or errors. The Vite production build passed with the existing chunk-size warning. TypeScript remained at 103 existing diagnostics. Disposable PostgreSQL seeding verified fresh, upgrade, and repeat runs and preserved an attached 6A draft.
- Manual frontend acceptance confirmed access to existing Text assignments and saved submissions, rejection of empty File-only submissions, and File-only upload, draft restoration, and final submission. A partially failed upload batch preserved successful uploads. Both mode accepted file-only and combined submissions, and a combined submission made through standalone detail was accessible in the workspace.
- Manual frontend acceptance also confirmed drag-and-drop upload, access to and downloads of existing 6A draft attachments in both entry points, rejection of uploads after finalization, and activity-list pagination through both workspace return controls.

### Milestone 7A — Timed Single-Choice Assessment Participation

- Implemented the single-choice start, resume, answer, expiry, and submission flow in the workspace and standalone assessment routes. The API enforces current access, attempt ownership, antiforgery, and result visibility.
- Automated verification passed 53 database-free tests, 115 PostgreSQL integration tests, and the backend Release and Vite production builds. TypeScript diagnostics decreased from 103 to 98 with no new diagnostics. Disposable migration and seed verification covered a fresh database, an upgrade preserving an existing attempt and assignment draft, and repeat seeding.
- Manual frontend acceptance confirmed that starting, leaving, resuming and reloading preserved the attempt and saved answers. A manual submission with one incorrect answer yielded 2/3 correct, 7/10 points and a score of 7 out of 10. A second attempt was unavailable at the one-attempt limit.
- Automatic expiration produced the Expired status and expected aggregate result. Returning restored activity-list page 2. Hidden results showed completion without scores or correct-answer counts. Blocking an answer save showed failure and retry controls without counting the answer as saved. Unblocking and retrying persisted the answer.

### Milestone 7B — Baseline Question Types and Flags

- The existing student attempt flow supports single-choice, multiple-select, short-text, and mixed assessments with persistent question flags. Expiry remains request-driven and grading uses the points captured at start. A missing or invalid source question blocks active-attempt grading and preserves persisted state.
- Automated verification passed 92 database-free tests, 124 PostgreSQL integration tests, the backend Release build, and the Vite production build. TypeScript diagnostics decreased from 98 to 97 with no additions.
- Disposable PostgreSQL databases verified fresh and repeated seeding, soft-deleted fixture preservation, and an upgrade preserving existing assessment content, attempts, assignment submissions, and an attachment. No migration was needed.
- Manual frontend acceptance confirmed mixed participation and weighted grading. Using `Return` on the case-sensitive question with the other answers correct yielded 3/4 correct, 7/10 points, and a score of 7 out of 10.
- Answers, flags, unflags, and acknowledged clears survived reload and resume. Flagging an unanswered question left the saved count unchanged. Workspace and standalone return paths restored their expected navigation and pagination.
- Throttled and blocked saves preserved the latest draft and error across question navigation. Unresolved answer failures blocked manual submission, retry restored saving, and cross-tab conflicts preserved the draft for reconciliation. Manual submission flushed pending text and produced the expected result. Expiry with an unconfirmed edit finalized the attempt, showed the notice on results, and kept scores hidden.
- Development fixtures are **Programming Mixed Questions** and **Timed Mixed Questions with Hidden Results** in **Introduction to Programming → Getting Started with Programming**.

## Milestone 7C.1 verification and rollout

- New protected starts verify Argon2id credentials. An owned attempt can resume after password rotation. A retake acknowledges the latest completed attempt and verifies the current password. Previous results remain accessible separately, subject to `ShowResults`.
- Password management checks ownership through the actual assessment activity and enforces antiforgery on changes. Student and management responses expose only the protection status.
- Automated verification passed 103 database-free tests, 130 PostgreSQL integration tests, and the backend Release and Vite production builds. TypeScript remained at the same 97 diagnostics.
- Disposable PostgreSQL checks verified fresh, upgrade, and repeat seeding, exact legacy credential conversion, rollback on interrupted conversion, and preservation of existing assessment attempts, assignment data, attachments, and owner-modified passwords.
- The development fixture is **Password-Protected Programming Check** in **Introduction to Programming → Getting Started with Programming**. It offers two three-minute attempts with visible results.
- Manual acceptance confirmed that empty and incorrect passwords consumed no attempts and the correct password started the assessment. Standalone resume restored answers and flags without password re-entry. The workspace return path restored pagination.
- Attempt #1 earned 3/3 correct, 10/10 points, and a score of 10 out of 10. Attempt #2 required password re-entry. Submitting `Break` instead of `break` earned 2/3 correct, 5/10 points, and a score of 5 out of 10. The two-attempt limit blocked another start. **View previous result** remained available before the retake and opened the latest completed attempt afterward. Resuming an expired attempt opened its result without consuming the remaining attempt.
- The development migration and conversion succeeded. Conversion found zero legacy credentials.
- Start and password-change requests share a limit of 20 per authenticated account per minute per API instance. Slow guessing and coordinated load across accounts or instances remain possible.

Stop older API instances before applying `20261130200809_AssessmentPasswordHash` to the intended database. With the API's `DefaultConnection` pointing to that same database, run the one-time conversion from the repository root.

```powershell
dotnet run --project Backend/Backend.Api --no-launch-profile -- --convert-assessment-passwords
```

The command exits without serving requests or running the development seeder. The migration separates legacy plaintext from hashes, and conversion hashes the original values and clears the legacy column in one transaction. A failed run rolls back. Legacy-protected starts remain blocked until conversion succeeds or their owner explicitly changes protection. Repeating conversion skips converted rows. Start the new API after conversion. Older API binaries cannot safely serve a converted database.

## Milestone 7C.2 verification and rollout

- Manual acceptance confirmed the four-question overview, captured weights of 2, 2, 3 and 3, and stable order, answers and flags across reload and standalone resume. Workspace navigation restored activity-list pagination.
- Attempt #1 earned 4/4 correct, 10/10 points and a score of 10 out of 10. The previous result remained available before the retake. Attempt #2 drew another valid combination and earned 3/4 correct, 7/10 points and a score of 7 out of 10 after one 3-point question was skipped.

- Grouped assessments validate every live candidate and reject mixed membership. A new attempt draws distinct questions within each group, shuffles them in group order, and captures the configured points per drawn question. Ungrouped assessments keep their existing order and individual weights.
- The committed baseline passed 120 database-free tests, including the startup regression test, and 137 PostgreSQL integration tests. The backend Release and Vite production builds passed, and TypeScript remained at the same 97 diagnostics. The earlier count of 119 preceded the committed startup regression test.
- Fixed a Development startup failure caused by Scrutor registering question-selection records through `IEquatable<T>`. A database-free startup regression test now validates the API service provider.
- Apply `20261201100257_AssessmentQuestionGroups` using the configured development migration workflow before starting the API in Development. Existing questions remain ungrouped and existing password credentials require no conversion for this migration.
- Disposable PostgreSQL checks verified fresh and upgrade migrations and repeat seeding. The upgrade preserved existing question and attempt IDs, active and finalized attempts, captured weights, answer versions, flags, deadlines, password hashes, assignments and attachments. Repeat seeding preserved group edits and soft-deleted fixture state.
- **Grouped Programming Check** is in **Introduction to Programming → Getting Started with Programming**. It draws two questions at 2 points and two at 3 points for a maximum of 10, with two timed attempts and visible results.

## Milestone 7D verification

- Automated verification passed 136 database-free tests, 141 PostgreSQL integration tests, and the backend Release and Vite production builds. TypeScript remained at 97 diagnostics. The clean 7C.2 commit reproduced 120 database-free tests, including the startup test already present in that commit, and 137 integration tests.
- The shared grouped and ungrouped attempt flow validates explicit Boolean keys and answers, omits keys from student responses, and gives full credit for a matching answer using captured points. The workspace restores acknowledged False as answered. Skipping awards zero points.
- No migration is needed. The existing **Welcome Quiz** uses its original True key. **Programming True/False Check** in **Introduction to Programming → Getting Started with Programming** provides a separate False-key fixture.
- Disposable PostgreSQL checks verified fresh seeding, an upgrade from the 7C.2 seed with existing Welcome Quiz history, and repeat seeding. Existing assessment, group, lesson and assignment fixture records were preserved.
- Manual frontend acceptance confirmed the existing Welcome Quiz produced the expected aggregate result for True. In Programming True/False Check, changing True to False counted as answered after acknowledgment. False and the question flag survived reload and standalone resume. Submitting the correct False answer produced the expected aggregate result.

## Milestone 8A.1 verification

- Automated verification passed 143 database-free tests, 157 PostgreSQL integration tests, and the backend solution Release build. Disposable PostgreSQL checks passed for fresh, upgrade from 7D, and repeat seeding. The upgrade preserved existing assessment attempts, assignment drafts, coding submissions, custom records, and soft-deleted fixtures.
- The development migration `20261201191305_CodingProblemFoundation` applied successfully. Manual API acceptance confirmed that an enrolled student retrieved **Introduction to VP-LMS → Welcome to the Course → Add Two Numbers** with the expected statement, constraints, execution limits, one visible example, and one Python profile. A valid submit returned HTTP 503 with `judge.execution_unavailable` and confirmed that no submission was created. Missing antiforgery returned HTTP 400 with `antiforgery.invalid`. An unenrolled student received HTTP 404.
- The source contract accepts up to 65,536 UTF-8 bytes. Frontend files were untouched. The last verified frontend baseline is the successful 7D Vite production build and 97 existing TypeScript diagnostics.

## Milestone 8A.2 Step 1

- The durable lifecycle is implemented and internally accepted. The public submission endpoint still returns HTTP 503 with `judge.execution_unavailable` after validation and creates no submissions. The worker host does not register the legacy consumer.
- Stop older API and worker instances before applying `20261202083222_JudgeSubmissionLifecycle`. It reconciles live legacy Queued and Running rows to SystemError and preserves existing source and results. A partial unique index permits one live active submission per student across problems. The migration blocks downgrade after any dispatch identity or captured result has been recorded.
- PostgreSQL guards claim, recovery, and finalization with status, dispatch identity where applicable, and database-clock deadlines. New claims capture case membership, order, and disclosure eligibility. Safe execution and controlled Docker verification belong to Step 2. Live dispatch and end-to-end verification belong to Step 3.
- Automated verification passed 145 database-free and 174 PostgreSQL integration tests and the backend solution Release build. EF reported no pending model changes. Disposable fresh, upgrade from 8A.1, and repeat seed checks passed, including preservation of legacy duplicate results and terminal submissions. The development database was outside the migration verification.
- The development migration `20261202083222_JudgeSubmissionLifecycle` was subsequently applied successfully. The overall 8A.2 checkpoint remains under implementation.

## Milestone 8A.2 Step 2

- Implemented and internally accepted for controlled Python execution on the dedicated Ubuntu VM. The runner uses the guarded claim and finalization path, fresh restricted containers, bounded I/O, and scoped cleanup. The overall 8A.2 checkpoint remains open.
- The corrected pinned image built successfully on native Docker Engine 29.10.1. Its non-root build check verified the root-owned launcher directory (0755), launcher file (0444), and readability. Image inspection confirmed UID/GID 10001:10001. Both tests used the rebuilt immutable image ID and the existing installation, workspace, and host lock.
- Manual Linux verification passed both real Docker tests with one pass and zero failures or skips each. `DiagnoseReviewedLauncherHandshake` (687 ms) received readiness, echoed input, exited 0 with empty stderr, and reported no OOM or engine error. `RunsOnlyTheReviewedProgramUnderTheProductionIsolationChecks` (about four seconds) passed all eight case assertions. External inspection found no containers and only the private workspace root and its empty installation directory, with no source, temporary workspace, or reconciliation marker remaining.
- Latest reported automation: 182 database-free tests passed, including 37 focused Python judge tests. The previous verified PostgreSQL baseline is 175 passing integration tests. The backend solution Release build passed. Frontend files were unchanged.
- Container inspection checks the requested memory and swap limits. Step 3 Gate A subsequently verified effective kernel memory equality. Visible runtime failures expose generated summaries and eligible bounded stdout. Detailed Python exceptions and tracebacks remain private.
- Acceptance covers reviewed programs on the isolated VM. Live API admission, RabbitMQ dispatch, consumer activation, and verification of a durable verdict through the API belong to Step 3. Unrestricted student execution remains disabled.

## Milestone 8A.2 Step 3

- Gate A is internally accepted. The operator rebuilt restricted-python-v3 on Ubuntu, verified UID/GID 10001:10001, and repinned the image to `sha256:fd0c620fe03e642782b74bb700f84d7290a014207ba557893977bcd2c37a79c6`. All three real Docker tests passed with zero failures or skips. The handshake and eight-case tests passed. The exact-memory test verified 128 MiB and 64 MiB and rejected the deliberate mismatch before readiness. External inspection found zero installation-labelled containers and an empty installation workspace.
- Gate B implements opt-in durable admission and bounded AMQP publication on the loopback API, and a consume-only worker with one delivery credit, guarded finalization, and failure-counting redelivery. Ordinary development keeps both paths disabled. No schema or frontend changes were required.
- Automated verification passed the backend solution Release build, 198 database-free .NET tests (including 37 focused Python judge tests and 16 messaging tests), 179 guarded PostgreSQL integration tests, and three standalone Python launcher tests. API publication outcomes and settlement decisions were exercised using controlled substitutes.
- The loopback Development API seeded the explicitly confirmed disposable database vp_lms_judge_verify. The enrolled fixture student retrieved Add Two Numbers with a 128 MiB limit, one example, and one compiler profile. The verification API was stopped.
- On December 6 the operator confirmed PostgreSQL authentication from Ubuntu (172.31.107.174) as vp8_worker after correcting a stale Hyper-V firewall interface binding on Windows (172.31.96.1). These Default Switch addresses are dynamic. The operator-provisioned vhost and quorum queue await authenticated delivery verification with both application accounts.
- Gate C still requires a real two-host submission, durable verdict retrieval, restricted worker writes, broker settlement and cleanup checks, and operator acceptance. See [the verification runbook](Backend/Backend.JudgeWorker/Docker/judge-python/GATE-C.md). Overall 8A.2 remains open.

## Current known issues

- The full frontend TypeScript check has unrelated errors in course workspace, activity, admin, assessment, shared UI, and legacy mock-data code; the Vite production build succeeds.
- Several frontend API modules/pages still use stale DTOs, missing methods, or backend routes that do not exist.
- The workspace appears to issue duplicate course, module, and activity GET requests during development. The cause is unconfirmed and investigation is deferred.
- The backend test-project build reported vulnerability warnings for AutoMapper 16.1.1 (`NU1903`, `GHSA-6vhm-j9h7-f9gh` and `GHSA-gpwp-5797-mjff`). Dependency remediation is outstanding.
- A process crash or ambiguous database commit may leave an orphaned physical assignment file. Unlinked assignment assets remain private.
- The student sidebar lacks an Assignments link.
- Coding execution is disabled by default. Keep older worker binaries stopped. The disposable verification network and its transport settings are limited to reviewed development workloads.
- Legacy coding submissions project results against current live test cases. Compiler and problem management operations are intentionally unmapped.
- The assessment countdown sometimes has poor text and icon contrast in its yellow warning state in dark mode. Browser-extension interference, including Dark Reader, is possible. The cause is unconfirmed and visual cleanup is deferred.
- Assessment expiry is request-driven. An abandoned attempt may remain unfinalized until an authorized attempt request processes it. Attempt deadlines and point weights are fixed, while prompts, options, and grading keys still reference the current assessment question.
- Unsaved assessment drafts live in the open page. In-app links and browser unload can warn about unresolved edits. Same-document history navigation and abrupt termination can bypass those warnings.
- Markdown fragment links such as `#overview` update the URL without scrolling to the heading. The cause is unconfirmed, and internal heading-anchor support is deferred.
- Lesson update and publish handlers still resolve course ownership through a module lookup using an activity ID. Correcting mutation authorization is deferred.

## Deferred features

- Lesson attachments and progress tracking are unimplemented in the student course workspace. The instructor lesson authoring workflow remains unverified.
- Instructor attachment access, submission review, and grading. Student UI for draft attachment removal, draft cancellation, and finalized-submission withdrawal.
- Assessment and question-group authoring, question-bank management, instructor review, detailed student attempt history and answer review, and background assessment expiry. Optional drag-and-drop, matching, ordering and coding question types remain unsupported.
- Actual coding judging, frontend participation, course-level problem listings, submission history, and additional languages.
- Instructor assignment authoring, admin reporting, activity feed, announcements, and gradebook.

## Important development context

- The frontend API base URL defaults to the local backend; CORS is configured for the Vite development origin.
- Use the existing API client for authenticated mutations; it handles the application's antiforgery header flow.
- File downloads must return the `IResult` from `FileEndpoints`/`FileService` directly rather than wrapping it in `TypedResults.Ok`.
- Run database-free tests with `Category!=Integration` and PostgreSQL-backed tests with `Category=Integration`. The integration tests require an explicit `VP_LMS_TEST_DB` connection.
