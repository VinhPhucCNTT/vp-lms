# VP-LMS Project Status

## Project overview

VP-LMS is a learning-management application with a React/Vite/TypeScript frontend and a .NET minimal-API backend using EF Core and PostgreSQL. The backend also provides file storage, JWT authentication, and opt-in Python judging through RabbitMQ and Docker.

## Current milestone

Milestone 6 (Student Assignment Participation within the Course Workspace) is complete. Both 6A (Assignment Access and Text Participation) and 6B (Secure File and Combined Assignment Participation) passed manual frontend acceptance.

Milestone 7A (Timed Single-Choice Assessment Participation) is implemented and manually accepted.

Milestone 7B (Baseline Question Types and Flags) is implemented and manually accepted.

Milestone 7C.1 (Password-Protected Assessment Participation) is implemented and manually accepted.

Milestone 7C.2 (Grouped Question Selection and Shuffling) is implemented and manually accepted.

Milestone 7D (True/False Participation) is implemented and manually accepted.

Milestone 7 (Student Assessment Participation) is complete within the agreed MVP scope, including request-driven expiry. Instructor assessment functionality remains deferred.

Milestone 8A.1 (Secure Coding Problem Foundation) is accepted. Milestone **8A.2 — Functional Python Judge** is implemented and accepted within the controlled-development MVP scope. The accepted implementation is `6b23ff65e1b27561a39c3b5b7ac346afb8d8f503`. Gate C made no application code changes. Execution remains disabled by default. Ordinary development returns HTTP 503 after validating a submission, without creating a row.

**8B — Student Coding Problem Participation** is complete and accepted within the Python-only controlled-development MVP scope. **8B.1 — Coding Problem Access and Editor Integration** and **8B.2 — Submit, Retrieve and Restore** are accepted. **8B.3 — Final Acceptance Verification** passed controlled two-host verification and operator manual acceptance. The accepted frontend implementation is `fe577ee9c927165afaa5bed423f6129a3a410e49`. The API and worker used the previously accepted 8A.2 backend revision.

**Milestone 9 — Instructor Assignment Review and Grading** is complete within the agreed assignment review, grading and student grade retrieval scope. **9A — Authorized Instructor Submission Review** is implemented, verified and manually accepted at `c60b7edea07d218166fb80cbe95598dc8d28f790`. **9B — Instructor Grading and Student Grade Retrieval** is implemented, verified and manually accepted at `b0df8ec14b9cf2d95b4d2ee8d3244bf99cc522df`.

**Milestone 10 — Instructor Course, Module and Lesson Publishing** is complete within the agreed Markdown-only MVP scope. **10A — Instructor Course Management** is implemented, verified, manually accepted and committed at `4e8747150e55f9d9655b3badcf32d5425798ae2d`.

**Milestone 10B — Instructor Module Management** is implemented, verified and manually accepted at `64eeabb43e9af9635c106f3f62927fbefdee6f79`. **10C — Instructor Lesson Management**, including the activity-count refinement, is verified and manually accepted at `a32c9d5eedb4c49586232749b27c2ee05725b3be`.

**Milestone 11 — Instructor Assignment Authoring** is complete within the approved reduced functional scope at `9ade1733a30f3761009a1e3b96ac2b0924de2b8d`. The remaining functional MVP work is deferred until after thesis submission.

## Near-term development roadmap

Milestone 11 closed the functional authoring work planned before thesis preparation. UI Readiness A and B are closed within the presentation scope recorded below. Application development is frozen for thesis finalization and submission. Remaining authoring and administration integrations are post-submission work.

Existing project requirements, backend authorization, validation, security and data-integrity safeguards continue to apply.

Deletion, reordering, lesson attachments, assessment authoring, question-bank management, coding-problem authoring and other outstanding features remain deferred until explicitly selected.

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
- The source contract accepts up to 65,536 UTF-8 bytes. Frontend files were untouched. At 8A.1, the frontend baseline was the successful 7D Vite production build and 97 existing TypeScript diagnostics.

## Milestone 8A.2 Step 1

- Step 1 implemented the durable lifecycle and was internally accepted. At that step, the public submission endpoint validated requests and returned HTTP 503 `judge.execution_unavailable`, and the worker host left the legacy consumer disabled.
- Stop older API and worker instances before applying `20261202083222_JudgeSubmissionLifecycle`. It reconciles live legacy Queued and Running rows to SystemError and preserves existing source and results. A partial unique index permits one live active submission per student across problems. The migration blocks downgrade after any dispatch identity or captured result has been recorded.
- PostgreSQL guards claim, recovery, and finalization with status, dispatch identity where applicable, and database-clock deadlines. New claims capture case membership, order, and disclosure eligibility. Safe execution and controlled Docker verification belong to Step 2. Live dispatch and end-to-end verification belong to Step 3.
- Automated verification passed 145 database-free and 174 PostgreSQL integration tests and the backend solution Release build. EF reported no pending model changes. Disposable fresh, upgrade from 8A.1, and repeat seed checks passed, including preservation of legacy duplicate results and terminal submissions. The development database was outside the migration verification.
- The development migration `20261202083222_JudgeSubmissionLifecycle` was subsequently applied successfully.

## Milestone 8A.2 Step 2

- Implemented and internally accepted for controlled Python execution on the dedicated Ubuntu VM. The runner uses the guarded claim and finalization path, fresh restricted containers, bounded I/O, and scoped cleanup.
- The corrected pinned image built successfully on native Docker Engine 29.10.1. Its non-root build check verified the root-owned launcher directory (0755), launcher file (0444), and readability. Image inspection confirmed UID/GID 10001:10001. Both tests used the rebuilt immutable image ID and the existing installation, workspace, and host lock.
- Manual Linux verification passed both real Docker tests with one pass and zero failures or skips each. `DiagnoseReviewedLauncherHandshake` (687 ms) received readiness, echoed input, exited 0 with empty stderr, and reported no OOM or engine error. `RunsOnlyTheReviewedProgramUnderTheProductionIsolationChecks` (about four seconds) passed all eight case assertions. External inspection found no containers and only the private workspace root and its empty installation directory, with no source, temporary workspace, or reconciliation marker remaining.
- At Step 2, 182 database-free tests passed, including 37 focused Python judge tests. The PostgreSQL baseline at the time was 175 passing integration tests. The backend solution Release build passed. Frontend files were unchanged.
- Container inspection checks the requested memory and swap limits. Step 3 Gate A subsequently verified effective kernel memory equality. Visible runtime failures expose generated summaries and eligible bounded stdout. Detailed Python exceptions and tracebacks remain private.
- Acceptance covers reviewed programs on the isolated VM. Live API admission, RabbitMQ dispatch, consumer activation, and verification of a durable verdict through the API belong to Step 3. Unrestricted student execution remains disabled.

## Milestone 8A.2 Step 3

- Gate A is internally accepted. The operator rebuilt restricted-python-v3 on Ubuntu, verified UID/GID 10001:10001, and repinned the image to `sha256:fd0c620fe03e642782b74bb700f84d7290a014207ba557893977bcd2c37a79c6`. All three real Docker tests passed with zero failures or skips. The handshake and eight-case tests passed. The exact-memory test verified 128 MiB and 64 MiB and rejected the deliberate mismatch before readiness. External inspection found zero installation-labelled containers and an empty installation workspace.
- Gate B implements opt-in durable admission and bounded AMQP publication on the loopback API, and a consume-only worker with one delivery credit, guarded finalization, and failure-counting redelivery. Ordinary development keeps both paths disabled. No schema or frontend changes were required.
- The accepted automated baseline passed the backend solution Release build, 198 database-free .NET tests, 179 guarded PostgreSQL integration tests, and three standalone Python launcher tests. API publication outcomes and settlement decisions used controlled substitutes. Frontend files were unchanged in 8A.2. The frontend baseline at that checkpoint was the successful 7D Vite production build with 97 existing TypeScript diagnostics.
- The loopback Development API seeded the explicitly confirmed disposable database vp_lms_judge_verify. The enrolled fixture student retrieved Add Two Numbers with a 128 MiB limit, one example, and one compiler profile. The verification API was stopped.
- On December 6 the operator confirmed PostgreSQL authentication from Ubuntu (172.31.107.174) as vp8_worker after correcting a stale Hyper-V firewall interface binding on Windows (172.31.96.1). These Default Switch addresses are dynamic.
- The operator accepted Gate C Batch 1 on December 6 at Gate B revision `6b23ff65`. Windows `172.24.192.1` and Ubuntu `172.24.206.203` matched the active firewall and PostgreSQL worker `/32` scope. Ubuntu reached TCP 5432 and 5672 and authenticated as `vp8_worker`. The worker passed preflight with the accepted image and existing installation lock. The API listened on `127.0.0.1:51839` and used `vp8_owner`.
- One reviewed Add Two Numbers submission returned HTTP 202 Queued with `juJTS` at `/api/coding-submissions/PKH3z/juJTS`. Authorized reads observed Queued, Running, then Accepted, with one visible pass and one hidden pass. PostgreSQL independently confirmed submission 7 and captured result rows 13 and 14. RabbitMQ showed one `vp8_worker` consumer in `vp_lms_8a2` and one unacknowledged delivery, which returned to zero while the consumer stayed attached. The API used the configured `vp8_api` identity. Its short-lived connection was not captured independently.
- After restarting both processes, fresh authentication returned HTTP 200 at the original Location with the identical verdict and case projection. All three PostgreSQL row versions stayed unchanged. Both processes stopped cleanly. Final checks found zero ready or unacknowledged messages, consumers, active submissions, installation-labelled containers, and workspace entries. The database retained the six records from the operator's earlier manual Gate C verification and the new Accepted submission, with 14 captured result rows and zero hidden diagnostic rows.
- The operator accepted Gate C Batch 2 on December 6 at the same revision. Five reviewed submissions each returned HTTP 202 Queued and reached public Failed with two captured cases. PostgreSQL confirmed WrongAnswer (`9-47i`), RuntimeError (`uYbdV`), TimeLimitExceeded (`t9QQX`), overflow classified as RuntimeError (`cSIbt`), and hidden-only RuntimeError (`dPOXR`). The first receipt collector rejected the valid hyphenated Sqid. Its ID was recovered from the new database row and the authorized route returned HTTP 200. The original Location header was not retained. The other four Location headers were captured directly.
- Visible results exposed bounded stdout for wrong output and generated summaries for the exception, timeout, and overflow. The hidden-only submission passed visibly and failed privately. Each hidden case response contained only its outcome. The hidden marker was present in stored source and absent from diagnostic columns and routine API and worker logs. No raw Python exception or traceback was found in those checks.
- Both Batch 2 processes shut down cleanly. Independent inspection found 12 terminal submissions and 24 captured results, including all seven prior submissions, with zero active submissions and zero hidden diagnostic rows. The accepted Batch 1 row versions stayed unchanged. The queue had zero ready or unacknowledged messages and zero consumers. The installation had no labelled containers, workspace entries, or reconciliation markers. Connection sampling again missed the short-lived API publisher.
- The operator accepted Gate C Batch 3 on December 7. `VL1zU` stayed Queued while the worker was stopped. A second valid POST returned 409 `judge.active_submission`. Four blank-source requests returned 400 and the seventh submission request in the window returned 429. Rejected requests created no rows. The worker then processed `VL1zU` to Accepted with two passing cases.
- The authorized GET recovered `zfAjK` to SystemError after its unchanged 120-second Queued lease. The worker settled its obsolete delivery with zero captured results and no row change. For `bfz3_`, SIGKILL followed a committed Running claim with two captured cases and one owned container. Restart reconciliation cleared the container, workspace and marker. The row was still Running with nine seconds left on its 45-second lease and the same row version after attachment. The redelivery drained, and authorized recovery after expiry returned SystemError with both cases Unevaluated.
- A single broker duplicate for `VL1zU` was accepted by the broker and rejected as obsolete by the unchanged worker. Docker recorded zero new owned containers and PostgreSQL row versions stayed unchanged. On RabbitMQ 4.3.1, a worker-only pre-claim connection fault for `1uynJ` produced four transfers: the initial unannotated delivery and `x-delivery-count` 1, 2 and 3. Each worker settlement was `Modified` with `delivery-failed=true`. The queue discarded the exhausted message under its limit-three policy. Authorized expiry recovery returned SystemError with zero captured results. A temporary loopback relay recorded only AMQP count and disposition metadata and was stopped.
- A connection refusal at an unused loopback AMQP port returned 503 `judge.dispatch_failed` for `RA8Ln`, with its original Location, durable SystemError, zero captured cases and zero active submissions. The API was restored. A deliberately absent immutable image caused the worker to exit before consuming. The accepted image was restored and normal preflight passed. The Location collector now preserves the actual header and validates the loopback origin and route without restricting opaque Sqids to alphanumeric characters.
- Final independent inspection found 17 terminal submissions and 28 captured results, zero active submissions, hidden diagnostic rows or verification database sessions, and unchanged row versions for all 12 prior submissions and 24 prior results. The queue had zero ready or unacknowledged messages and zero consumers. The installation had zero labelled containers, an empty workspace and no reconciliation markers. The verification API, worker and temporary relay stopped. Verification records were preserved.
- Broker sampling missed the short-lived API publisher connection. The original `9-47i` Location was not retained. Its ID, database row and authorized retrieval were verified. The corrected collector captured every Batch 3 Location. An early expiry probe left no recorded receipt, row or delivery. The subsequent durable expiry probe passed.
- Deterministic evidence covers ambiguous publication, publication/claim races, concurrent admission across problems, whole-job exhaustion, late finalization and cleanup quarantine. The lost database bookkeeping reply was not directly injected. The durable `Unknown` receipt fallback was reviewed in source. No tests were rerun for documentation closure.
- The operator accepted Gate C and closed 8A.2 on December 7 for reviewed, controlled development workloads. [Verification runbook](Backend/Backend.JudgeWorker/Docker/judge-python/GATE-C.md)

### Python judge deployment limitations

- Execution is opt-in and was verified on a dedicated Ubuntu Docker host with loopback Windows API access. Acceptance covers reviewed development workloads. An independent security audit and unrestricted production student use are outside this verification. The single-node RabbitMQ deployment has no multi-node failover. Verification uses local HTTP and plain AMQP. Local credentials use Windows DPAPI protection for the broker and student, PostgreSQL passfiles, and a permission-protected Ubuntu broker password file.
- Stale-state recovery is request-driven. There is no transactional outbox, automatic redispatch, or HTTP submission idempotency guarantee after a lost receipt. The six-per-minute student limit is per API instance.
- Hidden outcomes and coarse response timing can still disclose information. Visible failures can expose bounded stdout and generated runtime summaries. Raw Python exceptions and tracebacks are withheld. Legacy results project against current live test cases. Instructor compiler and problem management routes remain intentionally unmapped.
- AutoMapper 16.1.1 advisories `GHSA-6vhm-j9h7-f9gh` and `GHSA-gpwp-5797-mjff` remain outstanding. Direct test coverage of the lost-bookkeeping-reply fallback remains open.

### Milestone 8B.1 verification

- The Vite production build passed. TypeScript diagnostics decreased from 97 to 96 with no new diagnostics.
- Codex browser checks against the ordinary execution-disabled API covered the seeded problem, eligible Python profile, Monaco editing, direct navigation, reload, and course return. Simulated responses covered activity-list pagination, missing or mismatched content, retry, and profile variants. The simulation recorded no coding submission requests.
- User manual acceptance covered authorized detail, examples, limits, Monaco syntax highlighting, document suggestions and bracket closing, direct navigation and reload, throttled in-app problem switching, logout during a pending request, unenrolled access denial, and workspace return pagination. Lesson Markdown, assignment text submission and persistence, and assessment answer saving, flags, reload, autosave, submission, and grading passed. The local Programming Mixed Questions fixture was raised to five allowed attempts for this check.
- A delayed detail response completing after a different account signs in was not deterministically exercised during 8B.1.

### Milestone 8B.2 and 8B.3 verification

- **Build and focused client checks.** The Vite production build passed with the chunk-size warning. TypeScript remained at 96 existing diagnostics, with no additions or removals. The shared API client clears stored authentication on HTTP 401 only if the request still belongs to the current session. Controlled checks covered current-session clearing, delayed old-session 401 after replacement login, source validation, and the single antiforgery-protected application POST.
- **8B.2 browser checks.** The ordinary execution-disabled API rejected a valid submission without a receipt and preserved the draft. Controlled responses covered duplicate-click protection, Unknown and durable dispatch-failure receipts, conflict, rate limiting, malformed confirmation, GET-only recovery, URL precedence, account and activity isolation, delayed responses, and profile refresh. Polling preserved ongoing edits and the verdict stayed associated with its receipt.
- **8B.3 real two-host browser verification.** Fresh student login, credentialed CORS, and antiforgery worked with a temporary Vite override. The workspace opened Add Two Numbers and submitted reviewed Python. `gwpWo` was Accepted, `AOrpe` was Failed with visible stdout, and `M5xQP` was Failed with a visible runtime diagnostic. Terminal and Queued receipts survived reload and workspace re-entry without a new submission. The browser displayed real HTTP 409 and 429 responses while retaining its prior receipt. `ywR5s` completed Accepted after worker restart. `OvT0y` recovered to SystemError after its database-clock Queued deadline and polling preserved the draft. HTTP 503 `judge.dispatch_failed` returned the durable `eLSpV` receipt, which restored as SystemError after reload. A new Welcome Assignment text submission and a new Welcome Quiz start, answer save, reload, and submit passed through the shared client in the disposable database.
- **Independent API and PostgreSQL checks.** A fresh authenticated session retrieved all six receipts after the healthy API configuration was restored. Wrong-activity and other-student reads returned 404, and an unauthenticated read returned 401. Hidden result objects contained only `outcome`. PostgreSQL confirmed the stored verdicts and case counts, zero hidden diagnostic rows, and unchanged row versions for the prior verification records. The expired delivery settled without a row change. At the end of Codex's 8B.3 checkpoint, the temporary listeners and worker were stopped, the queue had zero ready or unacknowledged messages and zero consumers, and the installation had no labelled containers, workspace entries, or reconciliation markers.
- **Final operator manual acceptance.** A fresh student session opened Add Two Numbers and submitted `JcqVA`, which showed Accepted with one visible and one hidden pass. Reload and workspace re-entry restored the same receipt and submitted source. The result panel labelled the submitted source, unsaved edits were replaced on reload, and a new explicit submission replaced the displayed receipt. `MrxQP` and `NmC7v` showed Failed with permitted visible stdout and a generated runtime diagnostic, respectively, and hidden outcomes only. `n8B3T` showed Running with visible and hidden cases Unevaluated, supplementing Codex's Queued and terminal observations. The operator stopped the verification processes and manually confirmed queue and installation cleanliness.
- **Prior backend evidence.** The live worker crash, restricted execution, broker retry, and Running-lease recovery checks remain the accepted 8A.2 evidence. [8A.2 Step 3](#milestone-8a2-step-3) · [Gate C runbook](Backend/Backend.JudgeWorker/Docker/judge-python/GATE-C.md)

### Student coding limitations

- Execution remains disabled by default. Acceptance covers reviewed Python workloads in the controlled development setup. Production deployment and unrestricted execution remain outside this acceptance.
- Recovery requires a known submission ID. The browser keeps one pointer to the last locally known receipt per API target, authenticated account, and activity. The API exposes no submission-history listing and gives no HTTP submission idempotency guarantee.
- One application fetch does not guarantee exactly-once delivery. In the controlled socket-close simulation, one browser click yielded seven arrivals with complete JSON POST bodies. The responsible layer was not established. A separate focused client check observed one fetch invocation with no application retry. Duplicate durable submissions were outside the simulation.
- Unsaved editor drafts do not persist across reload. Bundled Monaco increases frontend asset size.

## Milestone 9A verification and acceptance

- The instructor submission list pages individual finalized rows by submission time and ID, with All, Awaiting grading and Graded filters. The dashboard shows finalized ungraded work and links to exact submission review. The detail shows submitted text, attachment metadata and any existing score or feedback. The dialog opens by submission Sqid and restores on reload.
- `GET /api/assignment-submission/instructor`, `GET /api/assignment-submission/pending/instructor`, `GET /api/assignment-submission/{submissionId}`, and `GET /api/assignment-submission/{submissionId}/files/{fileId}` require the instructor policy and actual course ownership. The submission must be finalized and the student, submission, assignment, Assignment activity, module and course must be live. Resource denial returns 404 after role authorization. Owners can review historical finalized submissions through live unpublished content, after assignment or enrollment closes, and after enrollment removal. Admin callers must meet the same ownership check. The scoped download checks the exact live attachment link, live file and matching student ownership and returns private, non-cacheable bytes with filename, content type and range support. Student participation and generic file authorization retain their existing behavior, including private student attachment access and public avatar and course images.
- At 9A acceptance, `GET`, `POST`, `PUT` and `DELETE /api/assignment-submission/{submissionId}/grade`, `GET /api/assignment-submission/student-self-grades` and `GET /api/assignment-submission/pending/student` returned 404. The retired assignment-scoped GETs were `/api/assignment/{activityId}/grades/`, `/api/assignment/{activityId}/grades/instructor`, `/api/assignment/{activityId}/submission/instructor-list`, `/api/assignment/{activityId}/submission/instructor-graded` and `/api/assignment/{activityId}/submission/instructor-ungraded`. Tests verified the retired routes could neither read nor mutate protected data. External consumers remain unverified. 9B restored grade POST and PUT only.
- **Automated implementation verification.** The backend Release and Vite production builds passed. The database-free suite passed 198 tests with three opt-in Docker tests skipped. The guarded PostgreSQL suite passed 182 tests, including the instructor read and attachment authorization, pagination, historical access, legacy containment and existing student assignment regressions. TypeScript diagnostics decreased from 96 to **90**, with six removed and no additions. **90** is the new frontend baseline.
- **Codex live browser verification.** Student Text, File and Both submissions were finalized in an isolated development database, including draft attachment restoration after reload. Owner review covered all three modes, dashboard navigation, dialog restoration after reload, a matching attachment SHA-256, and pagination of 15 finalized submissions across two pages. The Graded tab showed its empty state. The same direct review URL was unavailable to an unrelated instructor. After the disposable PostgreSQL server was restarted, **Try again** restored the persisted submission. Delayed cross-session responses and an isolated dashboard pending-request failure were not deterministically exercised.
- **Operator manual acceptance.** The operator prepared the seeded Welcome Assignment in **Introduction to VP-LMS → Welcome to the Course** by manually removing the previous development submission, attachment and file records and stored file. A new text-and-file submission persisted across reload. The owner reviewed matching text and downloaded the matching attachment. The same review URL was unavailable to the unrelated instructor. All manual acceptance checks passed. The removal was development fixture preparation. Student withdrawal and deletion remain outside the accepted workflow.
- 9A required no migration. Judge execution stayed disabled and Gate C was outside this verification. The closure records existing evidence without rerunning builds or tests.

## Milestone 9B verification and acceptance

- `POST /api/assignment-submission/{submissionId}/grade` creates one live grade and returns 409 for duplicate creation, including concurrent requests. `PUT` on the same path explicitly corrects the existing live grade and returns 404 if it is missing. Both accept `{score, feedbackText}` and return 200 with `{id, submissionId, graderId, score, feedbackText}`. Score must be an explicitly supplied JSON number from 0 through 100 in exact hundredths, with zero valid. Optional plain-text feedback is limited to 4,000 characters. Null or empty feedback clears it. Invalid input returns 400 without writing. Corrections preserve the grade ID, original grader and creation timestamp. The update timestamp advances when values change. The last successful authorized correction wins.
- Both writes enforce antiforgery and the 9A instructor policy, actual course ownership and live finalized-submission rules, including eligible historical work. Grading and student self-delete share the activity/student transaction lock. Integration tests verified both execution orders. A deletion that commits first prevents a grade from being created. A grade that commits first prevents deletion. Grade GET and DELETE remain unmapped and return 405 on the grade path. Other retired legacy routes still return 404.
- The instructor form restores persisted values, distinguishes zero from an ungraded submission, and refreshes review detail, list status and the pending queue after saving. After a conflict or unconfirmed save, it preserves the draft and requires a successful read of the stored grade before another write. The student’s own score and feedback are visible in the course workspace and standalone assignment detail. The accepted 9A review and 6A/6B student participation and attachment behavior are preserved.
- **Automated implementation verification.** The backend Release build passed. The database-free suite passed 212 tests with three opt-in Docker skips, and the guarded PostgreSQL suite passed 188 tests. The Vite production build passed on a lower-concurrency retry after the first attempt reached a Windows memory limit. The actual TypeScript comparison showed 90 diagnostics before and after, with no additions or removals. The 9B baseline was 90.
- **Codex live browser verification.** A text-and-file submission was finalized and reviewed in a disposable database. The form rejected an invalid score, saved and restored zero with feedback, and accepted fractional and maximum corrections and feedback clearing. Grade status and the pending queue refreshed. The student saw the persisted result in both detail views, and an unrelated instructor was denied. Instructor and student attachment downloads matched the uploaded bytes by SHA-256. A double-click produced one persisted result. HTTP requests were not independently counted.
- **Controlled checks against the live API.** A competing authorized POST triggered a real 409. The form loaded the stored grade and retained the pending draft for explicit correction. A disposable database interruption produced an unconfirmed save, and the form blocked further writes until a read-only check succeeded.
- **Source review.** Guards for responses arriving after account or selection changes were reviewed in code. That timing was not deterministically exercised in the browser.
- **Operator manual acceptance.** The operator prepared **Introduction to Programming → Getting Started with Programming → Attach a Program Note** by manually removing its prior development submission. A new combined submission contained `test` and `LICENSE.txt`. The owner saved 0 with `initial score`, confirmed persistence after reload, then corrected the grade to 75.25 and cleared feedback. The student confirmed 75.25 in both detail entry points and the assignment listing, and the attachment remained downloadable. All requested manual acceptance checks passed. The prior submission removal was fixture preparation. Student withdrawal and deletion remain outside the accepted workflow.
- 9B required no migration. Judge execution stayed disabled, and the worker and Gate C were outside this verification. Closure records existing verification without rerunning the builds or tests.

## Milestone 10A verification and acceptance

Accepted implementation revision `4e8747150e55f9d9655b3badcf32d5425798ae2d`.

- **Full implementation verification.** Backend Release and Vite production builds passed. 214 database-free tests passed, three opt-in Docker tests were skipped, and 201 guarded PostgreSQL tests passed. TypeScript went from 90 to 88 diagnostics, with zero additions and two removals. The existing Vite chunk-size warning and AutoMapper 16.1.1 advisories `GHSA-6vhm-j9h7-f9gh` and `GHSA-gpwp-5797-mjff` remain.
- **After the final frontend correction.** 12 focused course contract and guarded integration checks passed with zero failures or skips. The Vite production build passed. TypeScript remained at 88 with identical diagnostic text after accounting for line movement. These checks are separate from the full-suite totals.
- **Live browser.** An instructor created a departmentless course from the dashboard, edited and cleared its description, and verified reload persistence and duplicate-title validation. A student discovered it while closed, enrolled after opening, and accessed the empty workspace after closure. Unpublication showed the warning and made the enrollment unavailable and its direct URL inaccessible. Republication restored access. A separate UI-created course retained its Sqid, description and published/open flags after the API restarted. Student lesson, assessment and coding detail opened, and an assignment submission, instructor grade, and student score and feedback were verified.
- **Operator manual acceptance.** The operator accepted dashboard creation, unpublished and closed defaults, metadata edits, description clearing, reload persistence, duplicate-title validation, departmentless discovery, closed enrollment presentation, enrollment after opening, continued access after closure, the unpublication warning, the unavailable enrollment, direct student denial, restoration after republication and unrelated instructor denial. Browser Offline tests exercised frontend network failure for create and update, preservation of entered values and an authoritative read before retry. Offline mode did not establish committed-write response loss.
- **Controlled committed-write recovery.** On isolated PostgreSQL, a temporary loopback relay observed real HTTP 200 responses and truncated their bodies after headers. Independent SQL confirmed both the PATCH and POST committed. After the lost PATCH response, a failed recovery GET kept writes disabled. A successful authorized GET showed the committed state, preserved a newer draft and allowed a later intentional PATCH. Relay counts showed one initial PATCH and one later intentional PATCH. After the lost POST response, the owned list recovered the stored course by its Sqid without an additional application POST. SQL showed one row.
- **Transport replay and stale responses.** When the relay closed the connection before headers, Chromium replayed the committed POST. The replay returned HTTP 409 and SQL confirmed exactly one course. The final correction offers **Check My Courses** on 409 while preserving ordinary duplicate-title validation and title correction. A real delayed PATCH reply delivered after navigation left the second course unchanged. A real delayed create reply delivered after logout and student sign-in left the student interface and URL unchanged. These checks used actual API responses, relay request counts and database reads. Durable idempotency is deferred and transport replay remains possible.
- **Lifecycle and limits.** Enrollment checks eligibility at admission. A request that already passed the check may finish after closure or unpublication. Unpublication interrupts student access while preserving enrollments, descendant flags and participation history. Assessment deadlines continue and expiry is processed on an authorized request after access returns. Guarded tests verified restored assignment drafts, historical grades and coding records, and owner access to historical review during unpublication. Unavailable summaries omit protected draft metadata. Existing images are preserved. New uploads, replacement, department selection, and unrelated enrollment roster and administration authorization are deferred. Course title uniqueness prevented the duplicate row in the observed replay. Module and lesson creation will need separate consideration because their titles have no equivalent uniqueness constraint.
- No migration was required. Judge execution stayed disabled and Gate C was not used. [API contracts and route containment](docs/project-context/ARCHITECTURE.md#instructor-course-management)

## Milestone 10B verification and acceptance

Accepted implementation revision `64eeabb43e9af9635c106f3f62927fbefdee6f79`.

- **Automated verification.** 221 database-free and 211 guarded PostgreSQL tests passed, with three opt-in Docker skips. Backend Release and Vite production builds passed. TypeScript remained at 88 existing diagnostics with identical text after accounting for line positions. Fresh and upgrade migration verification passed, and EF reported no pending model changes. Existing build warnings remain.
- **Publication regressions.** Guarded tests exercised browsing and direct access across lessons, assignments, assessments and coding problems. They verified preservation and restoration of eligible participation records, assessment deadlines, descendant flags and historical instructor assignment review. Judge execution stayed disabled.
- **Controlled response loss.** One browser submit produced two POST arrivals with the same UUID when the connection closed before headers. The truncated-body case produced one POST arrival. Independent PostgreSQL queries confirmed one persisted row per operation. Exact GET recovery and explicit same-ID replay returned the corresponding module identities. The guarantee is at most one committed module per course and operation ID. HTTP delivery and replies can be repeated or lost.
- **Operator acceptance.** The operator applied the module creation identity migration successfully. Two modules with equal titles and distinct descriptions appended in order and started unpublished. Edits and description clearing persisted after reload. The unpublication warning, interruption of enrolled-student access and restoration on republication passed. DevTools Offline verified the unconfirmed state, same-tab pending restoration and the block on ordinary creation until resolution. Explicit retry succeeded when connectivity returned. The Offline test establishes network-failure recovery. Evidence for committed-response loss and transport replay comes from the controlled relay.
- **Recovery limits.** Same-tab reload recovery depends on available session storage and a retained operation identity. Closed tabs, other devices and lost identities fall outside the recovery contract. Blocked session storage and the browser conflict-clearing path were reviewed in source and remain unexecuted browser checks. Storage failure falls back to memory and displays a reload warning. Conflicts retain the pending UUID and require explicit clearing before a fresh submission. These limits were accepted for the MVP.

## Milestone 10C verification and acceptance

Accepted implementation revision `a32c9d5eedb4c49586232749b27c2ee05725b3be`. Milestone 10 is complete within the Markdown-only MVP.

- **Operator migration and authoring acceptance.** The read-only development activity-order preflight returned zero duplicate rows. Migration `20261209140746_LessonCreationIdentity` applied successfully to the intended development database. The operator confirmed activity pagination, equal-title lesson creation, unpublished defaults and append ordering, Markdown preview, editing, clearing and persistence after reload, and publication of empty lessons.
- **Operator student-access acceptance.** Unpublishing a lesson, its module or its course denied student access. Republication restored otherwise eligible access. Closing enrollment preserved access for an already enrolled student. Student Markdown rendered headings, lists and code blocks, and empty lessons showed the expected message. Existing sibling assignments, assessments and coding problems retained accessible details and saved state.
- **Operator recovery acceptance.** Offline creation recovery, same-tab pending-operation restoration and delayed creation recovery after switching modules or logging out worked. An unresolved creation blocked ordinary creation in its originating module while independent creation remained available in another module. Offline testing established network-failure recovery. The controlled relay established recovery after a committed write lost its response.
- **Original full implementation verification.** 224 database-free and 218 guarded PostgreSQL tests passed, with three opt-in Docker skips. Backend Release and Vite production builds passed. The 88 existing TypeScript diagnostics had identical diagnostic text after accounting for line movement. Fresh and populated upgrade migrations passed with the intended index predicates and existing records preserved. Fresh, post-upgrade and repeat seeding passed. EF reported no pending model changes. Atomic activity/subtype creation, rollback, ordering, concurrent replay, ownership, antiforgery, publication and participation regressions passed. Live Kestrel accepted 100,000 fully escaped Markdown code units and rejected an oversized request with HTTP 413 while preserving the saved lesson. Judge execution stayed disabled.
- **Activity-count refinement verification.** 34 focused guarded PostgreSQL tests and 224 database-free tests passed, with three opt-in Docker skips. Backend Release and Vite production builds passed, TypeScript diagnostic text stayed unchanged at 88, EF reported no pending model changes, and no additional migration was required. The database projection counted mixed activity types and drafts while applying lesson subtype eligibility. The tested page used three SQL commands for three modules, with totals projected in the module-page query. The count rose from five to six on creation and stayed at six on exact recovery and same-ID replay.
- **Controlled committed-response loss.** A temporary loopback relay used real Kestrel responses and a Node HTTP client. The pre-header close and truncated-body cases each produced one initial POST arrival and a second arrival after explicit same-ID retry. Independent PostgreSQL queries found one activity and one linked lesson per operation. Exact GET recovery and same-ID retry returned the original activity identity and order. Chromium automatic replay remains unverified for 10C. The accepted guarantee is at most one committed logical lesson creation per module and operation ID, with atomic activity, subtype and identity persistence. HTTP delivery can repeat or fail.
- **Final browser verification.** The original chat hit a Windows missing-path/kernel-assets initialization error. The built-in browser initialized in a fresh chat and reached the disposable environment. Cards showed **No activities**, **1 activity** and **2 activities**, with immediate refresh on save. Exact recovery after a module switch refreshed the original count from two to three. Recovery after signing back in kept the already-counted committed creation at four. Delayed creation left the destination module unchanged and showed no save notice in the student portal. Lesson selectors stayed disabled during a held save and the selected lesson was preserved after timeout. A reserved-operation conflict blocked ordinary creation until explicitly cleared. The API log recorded no creation POST from clearing. The checkpoint made no project changes and did not repeat suites, builds or transport checks.
- **Accepted browser limits.** A completed lesson selection switch during a delayed response, a delayed recovery response after a context change, forced session-storage write failure and a same-ID different-payload browser conflict remain unexercised. Source review traced storage failure to an in-memory copy of the UUID and payload and a reload warning. Failed storage updates or removal can leave older pending data after reload. Recovery requires the original operation identity and cannot be guaranteed after closing the tab, changing devices or losing that identity. These limits are nonblocking for the MVP. [Lesson management contracts](docs/project-context/ARCHITECTURE.md#instructor-lesson-management)

## Milestone 11 verification and acceptance

Accepted implementation revision `9ade1733a30f3761009a1e3b96ac2b0924de2b8d`.

The owned Activities panel supports assignment creation with submission settings and availability, owner-authorized detail, atomic title and Markdown edits, and independent publication. Creation atomically persists the activity, Assignment subtype and durable identity under the append lock shared with lessons. Exact recovery and explicit same-ID retry support at most one committed logical creation per module and operation ID. HTTP delivery can repeat or fail. Student participation, private attachments, historical owner review, grading and student grade retrieval remain available under the existing access rules. Both accepts text alone, files alone, or a combination. Submission mode, text and file restrictions and availability are fixed after creation. Post-creation settings editing, deletion, resource attachments, withdrawal, reordering, advanced grading and other activity authoring remain deferred.

- **Operator manual acceptance.** In a disposable course, the operator created a Both assignment with default submission restrictions. It started unpublished at the server-assigned append position, showed persisted settings read-only and rendered the Markdown preview. After publication, an enrolled student uploaded a file, confirmed its persistence and finalized with text and the attachment. The owner reviewed and graded the submission. The student received 99.25/100 and matching feedback. Both student and instructor attachment downloads worked. Unpublication interrupted student access while historical owner review remained available. Republication restored student access, saved work, score and feedback.
- **Automated verification.** Backend Release and Vite production builds passed. The database-free suite passed 227 tests with three opt-in Docker skips. The guarded PostgreSQL suite passed 230 tests with zero skips. TypeScript reported the same 88 existing diagnostics before and after, with identical files, codes and messages. EF reported no pending model changes. The existing migrations applied successfully through `dotnet ef database update` on a fresh disposable database. No Milestone 11 migration was required. Judge execution stayed disabled and Gate C was not repeated. Closure did not rerun the suites or builds.
- **Built-in browser.** The owner created an unpublished Both assignment with text and file limits, edited its Markdown, and published it. The enrolled student uploaded a text file, reopened the saved draft after reload, and finalized with text and the file. The owner reviewed the final work and saved 91.25 with feedback. The student saw both and downloaded the original file. Its SHA-256 matched the upload.
- **Built-in browser recovery.** With the module append lock held in the disposable database, the instructor switched modules during an in-flight creation. The original request and a newer unsent title survived same-tab reload. Exact check reported a miss while the operation was pending. Explicit same-ID retry confirmed the assignment and refreshed the originating module count from five to six. PostgreSQL showed one activity, one subtype and no row for the newer unsent draft. [Authoring contracts](docs/project-context/ARCHITECTURE.md#instructor-assignment-authoring)
- **Recovery limits.** Assignment-specific committed-response-loss injection and forced browser storage failure were not exercised. The controlled transport evidence from 10C is recorded separately. Source review shows that storage failures fall back to memory with a reload warning. Failed storage updates or removal can leave older data after reload. Recovery requires the original operation ID and can be lost when the tab closes or the device changes. [Frontend recovery](docs/project-context/FRONTEND_MAP.md#instructor-assignment-authoring)

## UI Readiness A and B closure

Closed on 2026-12-11. The operator visually accepted the student interfaces, instructor dashboard, My Courses, course creation dialog, submissions list and grading review, the instructor course-detail refinement, and the labeled instructor prototypes. The Milestone 11 functional baseline and its verification above remain accepted.

- **UI Readiness A — Functional presentation.** The instructor dashboard uses the owned-course list alongside live statistics and pending reviews. The student dashboard removes the progress and notification placeholders, and navigation exposes Assignments. Course-list headings remain visible in loading and error states. Assignment cards omit raw Markdown excerpts, and workspace and standalone details avoid repeated leading assignment titles. The countdown uses clearer warning and critical colors. Built-in browser checks covered dashboards, navigation, workspace and editor entry points, representative error and empty states, review detail, and normal, warning and critical timer colors in both themes.
- **Course detail and on-demand forms.** Course content opens to the module list. Course settings contains metadata, publication and enrollment controls. Add module, Add lesson and Add assignment reveal inline forms. Browser checks covered module and activity pagination, open and close behavior, tab switching, editable drafts, both Markdown previews, publication controls and read-only assignment settings. The final disabled assessment and coding actions were checked in the browser beside the working lesson and assignment actions. Existing API activity IDs remain separate from the prototype fixtures.
- **Focused browser recovery.** In the disposable database, a pending assignment and a newer unsent draft survived activity collapse, tab switching and same-tab reload. The recovery prompt remained discoverable. Exact check and same-ID retry raised the authoritative count from **five to six**. The count stayed at six after reload. An independent PostgreSQL query found one activity row, one assignment row and zero rows for the unsent draft.
- **UI Readiness B — Instructor prototypes.** Assessment listing, management and attempt review use existing sample fixtures. Question Banks uses owned and shared examples with expandable questions. Coding Problems is a read-only sample catalog. Browser checks covered list and detail navigation, local previews, filters and prototype labels. The final graded attempt copy acknowledges the existing sample grade, and the preview offers no save action. Real assessment authoring, instructor assessment grading, question-bank persistence and coding authoring remain deferred.
- **Administrator prototypes.** The dashboard, filtered user directory, audit log and read-only course catalog reuse sample fixtures. Reports and Settings show an unavailable state. The admin routes remain guarded. The browser redirected an instructor away from the admin user directory. An authorized administrator session was unavailable, so the four admin prototype pages and their navigation were checked in source only. Administrative CRUD, audit persistence and export, reporting and settings management remain unimplemented.
- **Final verification.** Vite production build passed with the existing chunk-size warning. The TypeScript baseline progressed from 88 at Milestone 11 to 85, 69 and finally **51 existing diagnostics**. The final comparison against 69 removed 18 diagnostic sites, with zero changed or new sites after ignoring line movement. `git diff --check` passed. The closure used the disposable environment for browser checks and did not repeat backend suites, transport experiments or judge execution. The ordinary development database received no writes.

## Current known issues

- PostgreSQL rejected generated SQL scripts during Milestone 11 verification setup due to syntax errors in historical migrations. Direct `dotnet ef database update` applied the existing migrations successfully to a fresh disposable database. Generated-script execution remains a tooling issue to investigate.
- The frontend TypeScript baseline is 51 existing diagnostics across course workspace, activity, assessment, shared UI and legacy fixture code. The Vite production build succeeds.
- Several frontend API modules/pages still use stale DTOs, missing methods, or backend routes that do not exist.
- The workspace appears to issue duplicate course, module, and activity GET requests during development. The cause is unconfirmed and investigation is deferred.
- The backend test-project build reported vulnerability warnings for AutoMapper 16.1.1 (`NU1903`, `GHSA-6vhm-j9h7-f9gh` and `GHSA-gpwp-5797-mjff`). Dependency remediation is outstanding.
- A process crash or ambiguous database commit may leave an orphaned physical assignment file. Unlinked assignment assets remain private.
- Assessment expiry is request-driven. An abandoned attempt may remain unfinalized until an authorized attempt request processes it. Attempt deadlines and point weights are fixed, while prompts, options, and grading keys still reference the current assessment question.
- Unsaved assessment drafts live in the open page. In-app links and browser unload can warn about unresolved edits. Same-document history navigation and abrupt termination can bypass those warnings.
- Markdown fragment links such as `#overview` update the URL without scrolling to the heading. The cause is unconfirmed, and internal heading-anchor support is deferred.
- The student course-list progress totals include live unpublished activities and activities under live unpublished modules. Student workspace and activity access use publication rules independently. Progress tracking remains deferred.
- The instructor dashboard's **Graded this week** calculation filters out work under unpublished modules. Owner review and grading of historical finalized submissions remain available through live unpublished content. Dashboard aggregate corrections remain deferred.

## Deferred features

- Lesson attachments, activity deletion and reordering, and student progress tracking remain deferred.
- Assignment grade deletion and student UI for draft attachment removal, draft cancellation and finalized-submission withdrawal remain deferred.
- Assessment and question-group authoring, question-bank management, instructor review, detailed student attempt history and answer review, and background assessment expiry. Optional drag-and-drop, matching, ordering and coding question types remain unsupported.
- Course-level coding problem listings, submission history, custom-input Run, additional languages, coding problem availability windows, and instructor coding authoring.
- Assignment and Assessment labels can be difficult to distinguish. Consider distinct activity-type icons, colors, or student-facing terminology during post-MVP refinement.
- Post-creation assignment submission settings editing, admin reporting, activity feed, announcements, and gradebook.

## Important development context

- The frontend API base URL defaults to the local backend; CORS is configured for the Vite development origin.
- Use the existing API client for authenticated mutations; it handles the application's antiforgery header flow.
- File downloads must return the `IResult` from `FileEndpoints`/`FileService` directly rather than wrapping it in `TypedResults.Ok`.
- Run database-free tests with `Category!=Integration` and PostgreSQL-backed tests with `Category=Integration`. The integration tests require an explicit `VP_LMS_TEST_DB` connection.
