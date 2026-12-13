# VP-LMS architecture

Accepted 10C implementation revision `a32c9d5eedb4c49586232749b27c2ee05725b3be` · Documentation date 2026-12-10

## Stack and ownership

| Path | Responsibility |
| --- | --- |
| `Backend/Backend.Api` | .NET 10 ASP.NET Core Minimal API. `Program.cs` composes middleware and DI. `Endpoints/` maps HTTP operations, `Services/` implements application logic, and `Core/` holds DTOs, mapping, validation and authorization helpers. |
| `Backend/Backend.Persistence` | EF Core 10 / Npgsql PostgreSQL model, `Data/AppDbContext.cs`, Fluent API configurations and migrations. Shared by the API and worker. |
| `Backend/Backend.Judge.Contracts` | Shared judge message and execution data types. |
| `Backend/Backend.JudgeWorker` | Opt-in .NET AMQP 1.0 consumer and restricted Python execution on a dedicated Linux Docker host. |
| `Backend/Backend.Api.Tests` | xUnit database-free checks and PostgreSQL API integration tests. |
| `Frontend` | React 19, TypeScript, Vite, React Router, Tailwind CSS and Radix UI. `src/features/` groups role-facing pages and API adapters. `src/lib/` holds the fetch client and request hook, `src/shared/` holds layouts, common UI, schemas and legacy fixtures, and `src/components/` holds UI primitives and theme components. `src/App.tsx` maps routes and `src/router/` holds route guards. |

## HTTP, security and files

- Browser pages call feature adapters through `Frontend/src/lib/api-client.ts`. The client reads `VITE_API_BASE_URL` and defaults to the local API. Minimal API handlers bind HTTP input, decode Sqid identifiers where applicable and use validators and services. Services use `IDbContextFactory<AppDbContext>` and map results to response DTOs, often with AutoMapper. Access decisions belong to the backend. Backend paths in this section and the judge section are relative to their respective projects.
- `Endpoints/AuthEndpoints.cs` and `Services/Auth/AuthenticationService.cs` implement login and JWT issuance with Argon2 password verification. The API validates signature, issuer, audience and lifetime. The frontend uses an opaque client ID to select a complete local credential record for each login, including byte-identical JWT replacements. The API client rechecks the initiating identity after antiforgery acquisition and targets only that identity for expiry. Assessment management opts into expiry on an antiforgery 401. Other editors retain their acquisition-failure recovery. The client sends the bearer header and the antiforgery cookie and `X-CSRF-TOKEN` on applicable mutations. The API enables credentialed CORS for the local Vite origin.
- Failed persistent sign-out blocks that session locally and exposes a retry. Where storage permits, a credential-free shared marker blocks other tabs and a tab marker retains the identity across reload. Retry removes only the affected record. A browser storage outage can prevent durable invalidation. These frontend checks leave issued JWTs and already-delivered server requests subject to existing server policy.
- `Program.cs` defines student/admin and instructor/admin role policies. Endpoint authorization and service checks vary by route. `CourseAuthorization` gates workspace metadata and lesson reads by ownership or enrollment and publication. Student assignment and assessment access predicates require enrollment and a published, live course, module and activity of the correct type. Submission and attempt operations also check caller ownership and route associations. Assignment upload and submit and assessment start, answer-save, flag and submit enforce antiforgery.
- The strict `IsAdmin` policy protects antiforgery-validated account creation through `POST /api/user` and read-only directory access through `GET /api/admin/users`. The directory explicitly excludes soft-deleted users, filters by literal case-insensitive name or email and optional role and active status, and orders by descending creation time and ID. PostgreSQL counts and pages within one repeatable-read snapshot. The dedicated row DTO contains the Sqid, names, email, role, active status and creation time. Responses are private and non-cacheable. Individual user reads require self or Admin access. Legacy registration, legacy directory and arbitrary-user mutation routes remain unmapped. [Account provisioning](../ADMIN_PROVISIONING.md) · [Directory acceptance](../../PROJECT_STATUS.md#milestone-12b--live-administrator-user-directory)
- `Services/Content/FileService.cs` writes bytes beneath the configured local filesystem root and stores relative paths and metadata in PostgreSQL (`FileAsset`). `GET /api/file/{fileId}` returns the service's file result directly with stored content type and original name. Avatars and course images remain public. Assets under `submissions/` or linked to an assignment, including through a deleted link, require the student policy, matching file and submission ownership, a live attachment link and current assignment access. Private responses use `Cache-Control: private, no-store`.

- Assignment upload, submit and self-delete use a PostgreSQL transaction-scoped advisory lock per activity and student. Upload stages bytes and commits draft, file metadata and attachment link together. Known failures clean up staged files. A crash or ambiguous commit can leave an orphaned file.
- Assessment start, answer-save, flag and finalization share a transaction-scoped lock per activity and student. `ParticipationQuestion` validates supported question types, projects public fields and normalizes answer data. Answer saves check the last saved version. The flag mutation writes the requested Boolean independently. Grading and final status commit together. Authorized attempt requests process expiry. Student Assessment Participation is complete within the accepted MVP.
- `QuestionSelectionService` validates availability and computes question count and points deterministically. New grouped attempts draw and shuffle distinct questions within each assessment-local group in group order. The attempt persists selected question IDs, order and points per draw. Existing ungrouped assessments retain their question order and weights. Apply `20261201100257_AssessmentQuestionGroups` before running the current API. True/false uses strict JSON Boolean keys and answers, with no extra fields, and student questions omit the keys. True/false required no migration.
- Assessment password management checks the intended role and course ownership through the assessment's actual activity and module, including live drafts. Password changes and removal require antiforgery. The API stores salted Argon2id hashes and exposes only `passwordRequired` as credential information. Start and password-change requests share a fixed-window limit of 20 per authenticated account per minute per API instance. This limits guessing bursts from one account on one instance. Slow guessing and coordinated load remain possible.
- Apply `20261130200809_AssessmentPasswordHash` and run the [credential conversion procedure](../../PROJECT_STATUS.md#milestone-7c1-verification-and-rollout) with older API instances stopped. Older binaries can misread converted assessments as unprotected. The migration blocks downgrade while hashes exist.

## Instructor course management

- `GET /api/course/instructor` lists live owned courses with title and publication filters before stable paging by title and ID. The response includes projected instructor names and enrollment counts. `GET /api/course/instructor/{courseId}` returns persisted metadata including `id`, `instructorId`, `title`, `description`, `backgroundFileId`, `isPublished` and `enrollmentOpen`.
- `POST /api/course` creates an unpublished and closed course owned by the caller. Multipart `PATCH /api/course/{courseId}` accepts title and description or a separate explicit `enrollmentOpen` update. Omitted fields are preserved and an empty description clears it. Titles are trimmed, nonblank and limited to 200 characters. Descriptions permit up to 10,000 characters. Duplicate live titles return HTTP 409. Uploads are rejected before any write.
- `POST /api/course/{courseId}/publish` and `POST /api/course/{courseId}/unpublish` set the desired publication state independently and safely on repeat. Writes return persisted course state. Management uses the Instructor/Admin role policy plus actual ownership of the live course. Course mutations and `POST /api/enrollment/enroll/{courseId}` validate antiforgery.
- Explore includes published courses without a department. The student course list represents an unpublished enrolled course as `{unavailable: {id}}`. Dashboard work counts use student access rules and workspace and activity reads still enforce publication. [10A verification](../../PROJECT_STATUS.md#milestone-10a-verification-and-acceptance)

## Instructor module management

- `GET /api/course/instructor/{courseId}/modules` returns live modules, including drafts, paged by order and ID with publication state. An optional exact `creationOperationId` filter applies before pagination and supports side-effect-free recovery. The existing student module contract is preserved.
- `POST /api/course/{courseId}/modules` requires a non-empty UUID, creates an unpublished module, and assigns order on the server. `PUT /api/module/{moduleId}` edits metadata only. Titles are trimmed and require 1–200 characters, and descriptions allow up to 10,000 characters. Null or empty description clears it.
- `POST /api/module/publish/{moduleId}` and `POST /api/module/unpublish/{moduleId}` set publication independently of the course. Repeat writes return persisted state. All management routes require Instructor/Admin policy and actual ownership of a live course. Module writes also require a live module where applicable, and all four mutations validate antiforgery.
- Apply `20261209075051_ModuleCreationIdentity` before running 10B. A course-scoped PostgreSQL transaction lock serializes append and UUID resolution. An equivalent replay returns the current module, while changed input or a reserved deleted UUID returns HTTP 409. [10B verification](../../PROJECT_STATUS.md#milestone-10b-verification-and-acceptance)

## Instructor lesson management

| Operation | Route |
| --- | --- |
| Paginated owned module activities | `GET /api/module/instructor/{moduleId}/activities` |
| Owned lesson detail | `GET /api/lesson/instructor/{activityId}` |
| Exact creation recovery | `GET /api/module/instructor/{moduleId}/lesson-creations/{operationId}` |
| Create an unpublished lesson | `POST /api/lesson/{moduleId}` |
| Edit title and Markdown | `PUT /api/lesson/{activityId}` |
| Set independent lesson publication | `POST /api/lesson/{activityId}/set-publish` |

- The Instructor/Admin policy is paired with actual course ownership and live course and module checks. Lesson detail, editing and publication also require a live activity of Lesson type with its linked Lesson subtype. Owners can manage drafts under live unpublished parents. All three mutations enforce antiforgery.
- Activity paging uses order and ID across live activity types and includes drafts. Lesson rows require their linked subtype. The owned module page projects `activityCount` with the same eligibility in the page query.
- Creation appends under a module-scoped PostgreSQL transaction lock and commits activity, subtype and creation identity together. Editing commits title and Markdown atomically. Publish and unpublish use an explicit Boolean independently of parent publication. Student access still uses existing enrollment, publication and subtype rules. Enrollment closure preserves existing student access, and changing publication preserves sibling and descendant state and participation records.
- The API trims titles and requires 1–200 characters. Markdown is required as a string, accepts empty content, and is limited to 100,000 UTF-16 code units. Both fields reject NUL. The mutation request limit is 640 KiB. The editor previews through the shared safe Markdown renderer without raw HTML execution.
- Creation requires a non-empty UUID. Exact GET looks up that UUID within the module and can return a null lesson when absent. Same-ID retry with matching original input returns the persisted lesson identity and order. Changed original input or a reserved identity for an unavailable lesson returns HTTP 409. [10C verification](../../PROJECT_STATUS.md#milestone-10c-verification-and-acceptance)

### Routes still unmapped after 10C

| Disposition | Operations |
| --- | --- |
| Deferred deletion and reordering | `DELETE /api/course/{courseId}`, `DELETE /api/module/{moduleId}`, `POST /api/module/reorder/{moduleId}`, `DELETE /api/activity/{activityId}`, `POST /api/activity/{activityId}/reorder` |
| Deferred progress | `GET /api/activity/{activityId}/progress`, `POST /api/activity/{activityId}/complete` |
| Retired legacy assignment authoring | `POST /api/assignment/{moduleId}`, `PUT /api/assignment/{activityId}`, `POST /api/assignment/{activityId}/set-publish` |
| Retired legacy assessment authoring | `POST /api/assessments/{moduleId}`, `PUT /api/assessments/{activityId}`, `POST /api/assessments/{activityId}/set-publish` |

Student course and content reads, assignment participation and attachments, assessment participation and password management, instructor assignment review and grading, and student coding access remain available. External API consumers were unverified.

## Instructor assignment authoring

| Operation | Route |
| --- | --- |
| Create an unpublished assignment | `POST /api/module/instructor/{moduleId}/assignments` |
| Check an exact creation operation | `GET /api/module/instructor/{moduleId}/assignment-creations/{operationId}` |
| Read and edit assignment metadata | `GET` and `PUT /api/assignment/instructor/{activityId}` |
| Set independent assignment publication | `POST /api/assignment/instructor/{activityId}/set-publish` |

- Management requires the Instructor/Admin policy and actual ownership through the live course and module. Activity operations validate the Assignment discriminator and subtype. Mutations enforce antiforgery. Management reads are private and non-cacheable. The legacy mutation routes remain unmapped.
- Creation reuses 10C's module append lock, UUID reservation and existing activity indexes. A versioned SHA-256 fingerprint records the effective original input. Activity, subtype and creation identity commit together. An equivalent replay returns the current saved assignment. Changed inputs and reserved unavailable identities return HTTP 409. An authorized recovery miss returns an empty assignment result.
- Title and Markdown remain editable. Submission mode, file and text limits, and UTC availability dates are set on creation. Both mode accepts text alone, files alone, or a combination. Publication preserves recorded work and owner review, and existing student access rules still apply. Post-creation settings editing is deferred.
- The accepted persistence guarantee is at most one committed logical creation per module and operation ID. HTTP delivery can repeat or fail. [Milestone 11 acceptance](../../PROJECT_STATUS.md#milestone-11-verification-and-acceptance)

## Instructor assessment draft and settings

| Operation | Route |
| --- | --- |
| Create an unpublished assessment | `POST /api/module/instructor/{moduleId}/assessments` |
| Check an exact creation operation | `GET /api/module/instructor/{moduleId}/assessment-creations/{operationId}` |
| Read and edit assessment settings | `GET` and `PUT /api/assessment/instructor/{activityId}` |

- Management requires Instructor/Admin authorization and actual ownership through the live course and module. Detail and update verify the Assessment activity discriminator and subtype. Mutations enforce antiforgery. Management reads are private and non-cacheable. Legacy assessment and question authoring routes remain unmapped.
- Creation reuses the module append lock and existing activity indexes. It commits the unpublished activity, assessment subtype, UUID and versioned fingerprint of the normalized original input together. An equivalent replay returns the current assessment. A changed input or unavailable or cross-type reservation returns HTTP 409. An authorized recovery miss returns a null assessment. These operations preserve at most one committed creation per module and UUID even if HTTP delivery repeats or fails.
- Management responses include an opaque `revision`. A settings PUT sends changed fields and `expectedRevision`. It returns HTTP 428 when that revision is missing and 412 when stale. The exclusive assessment lock covers the authoritative read, validation, strictly monotonic advance of the activity timestamp at PostgreSQL microsecond precision, and commit. That timestamp covers both title and subtype settings. Password credentials and the original creation fingerprint are independent. Omitted legacy settings stay intact, and existing attempt deadlines and captured data are preserved.
- Student start takes its existing activity/student lock first, then the shared assessment lock, both before authoritative reads. The assessment key splits the activity ID into two signed 32-bit halves in PostgreSQL's separate two-integer advisory key space. Other attempt operations retain the existing per-student lock. The student list reads settings and scores in a read-only Repeatable Read snapshot. A response that finalizes an attempt checks disclosure after grading commits.
- [13A acceptance](../../PROJECT_STATUS.md#milestone-13a--assessment-draft-and-settings) records the settings and student-start synchronization checks.

## Assessment-local question authoring

- `GET /api/assessment/instructor/{activityId}/questions` returns a private owner snapshot with local questions, group membership, totals, editing eligibility and revision. The same route accepts POST to append. PUT and DELETE on `/questions/{questionId}` edit and soft-remove. POST on `/questions/reorder` swaps adjacent questions. The existing Instructor/Admin policy also requires actual course ownership. Writes require antiforgery and `X-Assessment-Revision`.
- Writes check authorization, association, revision and eligibility inside the existing exclusive assessment transaction lock. The activity must be unpublished and ungrouped, with zero retained attempts. Question changes and monotonic revision advancement commit together. Adjacent ordering and soft removal preserve question identities. Group configuration and bank provenance are preserved.
- Authoring validates single-choice, multiple-select, short-text and true/false keys against the participation contract. New short-text keys reject embedded CR/LF after trimming. Student responses keep grading keys confidential. Conditional creation retry reuses the original payload and revision. Matching rows after intervening writes leave attribution unresolved.
- The owner snapshot includes a publication eligibility advisory. Any retained attempt permanently freezes question content, including after unpublication. [13B acceptance](../../PROJECT_STATUS.md#milestone-13b--assessment-local-question-authoring)

## Assessment publication and participation

- `POST /api/assessment/instructor/{activityId}/set-publish` accepts `isPublished` and `expectedRevision`. It requires Instructor/Admin policy, actual course ownership, live associations and antiforgery. The exclusive assessment transaction lock covers the revision check, validation for Publish, and the state transition. A transition advances the shared revision at PostgreSQL microsecond precision. Matching-state requests retain the revision, and requests to publish still validate. Validation uses persisted questions and the selection plan, including legacy key answerability and timing compatibility. Owners can withdraw invalid published content.
- Student access requires published ancestors and a live enrollment as well as assessment publication. Unpublication interrupts subsequent access checks. Already-authorized operations may complete, and original attempt deadlines continue. Republication restores eligible access, request-driven expiry and current result disclosure. Every serving API instance must use the student-first/shared-assessment-second start protocol before publication is enabled.
- The live editor uses the existing owner password endpoints. Password writes remain independent of the assessment revision and retain committed-read admission semantics. Protected starts and retakes use the credential read during admission, and owned active-attempt resume is password-free. A protection-status read after an uncertain write cannot identify the saved password. Legacy credential conversion remains required where applicable.
- The basic assessment workflow is operator-accepted. Copying bank questions into assessments and grouped authoring remain 14B work. Background expiry and detailed attempt review remain deferred. [13C acceptance and rollout](../../PROJECT_STATUS.md#milestone-13c--assessment-publication-and-participation)

## Owned question-bank management

- `/api/question-bank/instructor` exposes paginated bank and question listings, creation, edits, and soft removal. Both Instructor and Admin roles must own the bank. Question operations bind the exact question ID to the requested live owned bank. Owner responses are private and non-cacheable, and mutations require antiforgery.
- Creation requires a live owned course, which may be unpublished. The service derives both ownership fields from the caller and fixes the course association at creation. Bank questions share the assessment-local four-type content validator and owner projection. Assessment points remain specific to local assessment questions.
- Question writes and bank removal synchronize on the bank row. Removing a bank retains source questions and hides them behind the deleted parent. Source edits and soft removal preserve assessment-local copies, provenance, and attempt history. Shared and published banks remain deferred. [14A acceptance and 14B obligations](../../PROJECT_STATUS.md#milestone-14a--owned-question-bank-management)

## Instructor assignment review and grading

`SubmissionEndpoints` maps the global paginated list, pending queue, exact submission detail and submission-scoped file download under `/api/assignment-submission`. `InstructorSubmissionAccess` checks actual course ownership through the live assignment, Assignment activity, module and course, and requires a live finalized submission from a live student. Owners retain historical review access through live unpublished content and after closure or enrollment removal. The instructor policy admits Instructor and Admin roles, with the same owner check for both.

Detail reads expose submitted text, minimal file metadata and any existing grade and feedback. `GET /api/assignment-submission/{submissionId}/files/{fileId}` verifies the live attachment association and matching student ownership before returning the binary file result. The read routes use `Cache-Control: private, no-store`. The generic file endpoint retains its student and public-image rules. [9A contracts and verification](../../PROJECT_STATUS.md#milestone-9a-verification-and-acceptance)

`POST /api/assignment-submission/{submissionId}/grade` creates a grade and returns 409 if one already exists. `PUT` on the same path corrects an existing grade and returns 404 if it is missing. Both enforce antiforgery and the 9A ownership and finalized-submission rules. `AssignmentGradeService` rechecks eligibility after taking the activity/student transaction lock also used by submit, upload and self-delete. A committed deletion blocks grading, and a committed grade blocks self-delete. Grade GET and DELETE remain unmapped and return 405. Other retired legacy routes remain unavailable. The student’s own-submission read serves the persisted score and feedback to both assignment detail views under existing student authorization. 9B required no migration. [9B contracts and verification](../../PROJECT_STATUS.md#milestone-9b-verification-and-acceptance)

## Coding judge

`CodingProblemEndpoints` and `JudgeSubmissionEndpoints` enforce a Student role and current student enrollment through the live, published course, module, and Problem activity. Closing enrollment preserves current access. Student DTOs expose visible examples, trusted profile choices, and owned existing submissions. Submission reads enforce activity association when the route includes it and return private, non-cacheable responses.

- The accepted two-host setup ran the loopback API, PostgreSQL and single-node RabbitMQ 4.3.1 on Windows, with the worker and native Docker on a dedicated Ubuntu VM. It used a disposable database, separate API and worker database roles, publish-only and consume-only broker accounts, and an operator-provisioned quorum queue. Both applications default to `JudgeIntegration:Enabled=false`. With execution disabled, a valid POST returns HTTP 503 `judge.execution_unavailable` before persistence. Keep old worker binaries stopped.
- Enabled POST validates antiforgery, the problem-specific trusted Python profile, and up to 65,536 UTF-8 bytes of source. It commits a Queued row and dispatch identity before attempting bounded AMQP publication. The message contains the internal submission ID and dispatch token. A partial unique index permits one active submission per student across problems. The API enforces six submission requests per student per minute per instance. HTTP 202 includes the durable Sqid and Location. A definite publication failure on the still-Queued row produces durable SystemError and HTTP 503 `judge.dispatch_failed` with the Location. Ambiguous confirmation leaves a recoverable durable row. A lost database bookkeeping reply can return a durable receipt with status `Unknown`.
- A worker with one delivery credit claims only an eligible matching Queued row before its PostgreSQL-clock deadline. Claiming and capturing the ordered case rows commit together. Finalization checks the matching Running lease and commits result updates and terminal verdict atomically. Authorized reads can recover expired Queued or Running rows, and subsequent admission can recover expired rows for that student. There is no periodic recovery, transactional outbox, automatic redispatch or HTTP submission idempotency guarantee after a lost receipt.
- The worker accepts a finalized delivery, rejects malformed or obsolete deliveries, and uses failure-counting AMQP settlement for retryable pre-claim failures. Cancellation can leave a transfer unsettled. The verified quorum queue used delivery limit three. Live observation captured the initial transfer and counts 1, 2 and 3, each followed by `Modified` with `delivery-failed=true`.
- The runner verifies the local immutable `restricted-python-v3` image and UID/GID `10001:10001`. Each case runs in a fresh container with network disabled, a read-only root and source mount, dropped capabilities, AppArmor and seccomp checks, bounded time and output, CPU/PID/memory limits, and a bounded scratch filesystem. A file lock binds the installation to its workspace. The worker verifies and reconciles installation-owned resources at startup, retains markers for unresolved cleanup, and quarantines execution when cleanup cannot be confirmed. A missing pinned image stops startup before consumer attachment.
- Acceptance covers reviewed Python workloads in the controlled development setup. Local transport and credential storage, the single broker node, dependencies with outstanding advisories, and the absence of an independent security audit limit deployment. The accepted backend implementation remains `6b23ff65e1b27561a39c3b5b7ac346afb8d8f503`. [Verification runbook](../../Backend/Backend.JudgeWorker/Docker/judge-python/GATE-C.md)

## Student coding frontend

- The course workspace opens the coding page by activity Sqid and retains the originating module and activity-list page for return navigation. The page reads authorized detail from `GET /api/coding-problems/{activityId}` and checks its course and activity identities. The feature lazily loads the React Monaco wrapper with locally bundled assets and workers and configures the editor for Python.
- Explicit Submit sends the selected profile ID and original source to `POST /api/coding-submissions/{activityId}` through the authenticated antiforgery client. A synchronous guard prevents duplicate clicks, and the workspace blocks Submit while it tracks an active receipt. The adapter preserves valid receipts from HTTP 202 and durable HTTP 503 dispatch failures using the response body. An uncertain response warns that submission may have occurred. The application sends no automatic POST retry.
- The page replaces the current URL with `?submission=<Sqid>` when it accepts a receipt in the active workspace. An explicit URL ID takes precedence over one locally known ID per API target, account, and activity. Only the ID is stored in the browser pointer, with an in-memory fallback when storage fails. A late receipt can update its originating pointer without navigating the current view. Explicit IDs and pointers always require the authorized `GET /api/coding-submissions/{activityId}/{submissionId}`.
- The result hook reads immediately, then waits about two seconds between pending reads, within a three-minute automatic polling budget. It bounds individual requests and transient retries, aborts stale reads, and stops automatic polling on a terminal verdict or access failure. **Check result** issues GET only. Browser timeout and retry exhaustion leave the server verdict unresolved. The page may initialize an untouched editor from persisted submitted source. In-session edits survive polling, and unsaved drafts do not survive reload. [Frontend map](FRONTEND_MAP.md) · [8B verification](../../PROJECT_STATUS.md#milestone-8b2-and-8b3-verification)

## Testing

`Backend/Backend.Api.Tests/README.md` describes the database-free suite and the opt-in PostgreSQL suite. `Integration/WorkspaceApiFactory.cs` hosts the actual API and tests authenticate through JWT login. The integration suite uses an explicitly configured dedicated database, migrated schema and isolated fixtures. Coverage includes workspace and lesson reads, assignment access and submission modes, attachment privacy and failure recovery, and assessment authorization, timing, mixed answer persistence, flags, concurrent mutations, grading, result visibility, grouped selection and true/false contracts. The prior 8A.2 baseline passed 198 database-free .NET tests, 179 PostgreSQL integration tests, three standalone Python launcher tests and the backend solution Release build. Three separate controlled tests ran against real Linux Docker. Gate C exercised the live Windows API, PostgreSQL and RabbitMQ with the Ubuntu worker. The lost-bookkeeping-reply fallback was reviewed in source. [8A.2 verification](../../PROJECT_STATUS.md#milestone-8a2-step-3)

The accepted 8B frontend passed the Vite production build with 96 existing TypeScript diagnostics. 8B verification included controlled client and browser checks, live two-host browser submissions, independent API and PostgreSQL checks, and final operator manual acceptance. [8B verification](../../PROJECT_STATUS.md#milestone-8b2-and-8b3-verification)

9A passed 198 database-free tests with three opt-in Docker skips, 182 guarded PostgreSQL tests, the backend Release build and the Vite production build. Live browser checks and operator manual acceptance verified the instructor review workflow. [9A verification](../../PROJECT_STATUS.md#milestone-9a-verification-and-acceptance)

9B passed 212 database-free tests with three opt-in Docker skips, 188 guarded PostgreSQL tests, the backend Release build and the Vite production build. The 9B frontend baseline was 90 diagnostics. Live browser and operator checks verified grading, correction and student grade retrieval. [9B verification](../../PROJECT_STATUS.md#milestone-9b-verification-and-acceptance)

10A full verification passed 214 database-free and 201 guarded PostgreSQL checks, with three opt-in Docker skips and both production builds passing. The final frontend correction passed 12 separate focused checks and retained 88 TypeScript diagnostics. [10A verification](../../PROJECT_STATUS.md#milestone-10a-verification-and-acceptance)

## OpenAPI export

The API uses built-in ASP.NET Core OpenAPI (`AddOpenApi`, `MapOpenApi`) and Scalar (`MapScalarApiReference`). HTTP startup requires a privately configured signing secret. The Development profile also runs the database seeder, so provide a migrated local PostgreSQL database suitable for development seeding. From the repository root, start the API and export from another terminal. [Signing secret setup](../ADMIN_PROVISIONING.md#configure-the-api-signing-secret)

```powershell
dotnet run --project Backend/Backend.Api --launch-profile http
curl.exe --fail --silent --show-error http://localhost:5039/openapi/v1.json --output openapi.json
```

Scalar is available at `http://localhost:5039/scalar/v1`. Use the document as a route and schema reference. It covers runtime-mapped endpoints, including Development routes. `Core/Helpers/BearerSecuritySchemeTransformer.cs` adds a bearer requirement to every documented operation, including public operations. Handlers returning generic `IResult` may have incomplete response metadata. Confirm status codes, authorization and antiforgery behavior against the handlers. No dedicated build-time exporter was found.

During the 2026-11-26 documentation review, the API built successfully. A Development host against disposable PostgreSQL returned HTTP 200 and parseable OpenAPI 3.1.1 JSON with 83 paths, 67 component schemas and a Bearer security scheme. Verification covered generation and JSON parsing. Scalar rendering and downstream client generation were outside this check.
