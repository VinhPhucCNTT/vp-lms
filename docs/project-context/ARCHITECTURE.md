# VP-LMS architecture

Source commit `e5fd1e1dbada84bda67cdd06a6baf9b719be65ee` · Documentation date 2026-12-02

## Stack and ownership

| Path | Responsibility |
| --- | --- |
| `Backend/Backend.Api` | .NET 10 ASP.NET Core Minimal API. `Program.cs` composes middleware and DI. `Endpoints/` maps HTTP operations, `Services/` implements application logic, and `Core/` holds DTOs, mapping, validation and authorization helpers. |
| `Backend/Backend.Persistence` | EF Core 10 / Npgsql PostgreSQL model, `Data/AppDbContext.cs`, Fluent API configurations and migrations. Shared by the API and worker. |
| `Backend/Backend.Judge.Contracts` | Shared judge message and execution data types. |
| `Backend/Backend.JudgeWorker` | .NET hosted RabbitMQ consumer and Docker-based judging. |
| `Backend/Backend.Api.Tests` | xUnit database-free checks and PostgreSQL API integration tests. |
| `Frontend` | React 19, TypeScript, Vite, React Router, Tailwind CSS and Radix UI. `src/features/` groups role-facing pages and API adapters. `src/lib/` holds the fetch client and request hook, `src/shared/` holds layouts, common UI, schemas and legacy fixtures, and `src/components/` holds UI primitives and theme components. `src/App.tsx` maps routes and `src/router/` holds route guards. |

## HTTP, security and files

- Browser pages call feature adapters through `Frontend/src/lib/api-client.ts`. The client reads `VITE_API_BASE_URL` and defaults to the local API. Minimal API handlers bind HTTP input, decode Sqid identifiers where applicable and use validators and services. Services use `IDbContextFactory<AppDbContext>` and map results to response DTOs, often with AutoMapper. Access decisions belong to the backend. Backend paths in this section and the judge section are relative to their respective projects.
- `Endpoints/AuthEndpoints.cs` and `Services/Auth/AuthenticationService.cs` implement login and JWT issuance with Argon2 password verification. The API validates signature, issuer, audience and lifetime. The frontend keeps the token and user in local storage and sends the bearer header. The client fetches an antiforgery token and sends the cookie and `X-CSRF-TOKEN` on applicable mutations. The API enables credentialed CORS for the local Vite origin.
- `Program.cs` defines student/admin and instructor/admin role policies. Endpoint authorization and service checks vary by route. `CourseAuthorization` gates workspace metadata and lesson reads by ownership or enrollment and publication. Student assignment and assessment access predicates require enrollment and a published, live course, module and activity of the correct type. Submission and attempt operations also check caller ownership and route associations. Assignment upload and submit and assessment start, answer-save, flag and submit enforce antiforgery. `UserEndpoints.cs` references `IsAdmin`, with no matching registration found in `Program.cs`. Treat other routes as requiring individual review.
- `Services/Content/FileService.cs` writes bytes beneath the configured local filesystem root and stores relative paths and metadata in PostgreSQL (`FileAsset`). `Endpoints/FileEndpoints.cs` returns the service's file result directly with stored content type and original name. Avatars and course images remain public. Assets under `submissions/` or linked to an assignment, including through a deleted link, require authentication, matching file and submission ownership, a live attachment link and current assignment access. Private responses use `Cache-Control: private, no-store`.

- Assignment upload, submit and self-delete use a PostgreSQL transaction-scoped advisory lock per activity and student. Upload stages bytes and commits draft, file metadata and attachment link together. Known failures clean up staged files. A crash or ambiguous commit can leave an orphaned file.
- Assessment start, answer-save, flag and finalization share a transaction-scoped lock per activity and student. `ParticipationQuestion` validates supported question types, projects public fields and normalizes answer data. Answer saves check the last saved version. The flag mutation writes the requested Boolean independently. Grading and final status commit together. Authorized attempt requests process expiry. Student Assessment Participation is complete within the accepted MVP.
- `QuestionSelectionService` validates availability and computes question count and points deterministically. New grouped attempts draw and shuffle distinct questions within each assessment-local group in group order. The attempt persists selected question IDs, order and points per draw. Existing ungrouped assessments retain their question order and weights. Apply `20261201100257_AssessmentQuestionGroups` before running the current API. True/false uses strict JSON Boolean keys and answers, with no extra fields, and student questions omit the keys. True/false required no migration.
- Assessment password management checks the intended role and course ownership through the assessment's actual activity and module, including live drafts. Password changes and removal require antiforgery. The API stores salted Argon2id hashes and exposes only `passwordRequired` as credential information. Start and password-change requests share a fixed-window limit of 20 per authenticated account per minute per API instance. This limits guessing bursts from one account on one instance. Slow guessing and coordinated load remain possible.
- Apply `20261130200809_AssessmentPasswordHash` and run the [credential conversion procedure](../../PROJECT_STATUS.md#milestone-7c1-verification-and-rollout) with older API instances stopped. Older binaries can misread converted assessments as unprotected. The migration blocks downgrade while hashes exist.

## Coding judge

`CodingProblemEndpoints` and `JudgeSubmissionEndpoints` enforce a Student role and current student enrollment through the live, published course, module, and Problem activity. Closing enrollment preserves current access. Student DTOs expose visible examples, trusted profile choices, and owned existing submissions. Submission reads enforce activity association when the route includes it and return private, non-cacheable responses.

Submission POST validates antiforgery, the problem-specific trusted profile, and source text up to 65,536 UTF-8 bytes. Valid requests return HTTP 503 with `judge.execution_unavailable` before persistence. The API publisher and Development judge-test route were removed. Compiler and problem management routes are intentionally unmapped. Development seeds a trusted Python profile for Add Two Numbers. Python execution remains unverified.

The legacy worker still registers a RabbitMQ consumer and has Docker execution code. Keep it stopped until repaired, particularly where old queue messages may exist. Actual judge dispatch, execution, and frontend participation are deferred. See [FRONTEND_MAP.md](FRONTEND_MAP.md).

## Testing

`Backend/Backend.Api.Tests/README.md` describes the database-free suite and the opt-in PostgreSQL suite. `Integration/WorkspaceApiFactory.cs` hosts the actual API and tests authenticate through JWT login. The integration suite uses an explicitly configured dedicated database, migrated schema and isolated fixtures. Coverage includes workspace and lesson reads, assignment access and submission modes, attachment privacy and failure recovery, and assessment authorization, timing, mixed answer persistence, flags, concurrent mutations, grading, result visibility, grouped selection and true/false contracts. Coding coverage includes authorization, profile and source validation, safe result projection, and disabled execution. The 8A.1 baseline passed 143 database-free and 157 PostgreSQL integration tests, the backend solution Release build, and disposable fresh, upgrade, and repeat checks. Manual API acceptance covered the development migration, detail access, validation, and denied access. The last frontend verification is the 7D Vite build with 97 existing TypeScript diagnostics. [PROJECT_STATUS.md](../../PROJECT_STATUS.md#milestone-8a1-verification)

## OpenAPI export

The API uses built-in ASP.NET Core OpenAPI (`AddOpenApi`, `MapOpenApi`) and Scalar (`MapScalarApiReference`). The Development profile runs the database seeder before exposing either endpoint, so provide a migrated local PostgreSQL database suitable for development seeding. From the repository root, run the first command and then export from another terminal.

```powershell
dotnet run --project Backend/Backend.Api --launch-profile http
curl.exe --fail --silent --show-error http://localhost:5039/openapi/v1.json --output openapi.json
```

Scalar is available at `http://localhost:5039/scalar/v1`. Use the document as a route and schema reference. It covers runtime-mapped endpoints, including Development routes. `Core/Helpers/BearerSecuritySchemeTransformer.cs` adds a bearer requirement to every documented operation, including public operations. Handlers returning generic `IResult` may have incomplete response metadata. Confirm status codes, authorization and antiforgery behavior against the handlers. No dedicated build-time exporter was found.

During the 2026-11-26 documentation review, the API built successfully. A Development host against disposable PostgreSQL returned HTTP 200 and parseable OpenAPI 3.1.1 JSON with 83 paths, 67 component schemas and a Bearer security scheme. Verification covered generation and JSON parsing. Scalar rendering and downstream client generation were outside this check.
