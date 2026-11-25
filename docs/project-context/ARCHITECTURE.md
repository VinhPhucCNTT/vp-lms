# VP-LMS architecture

Source commit `c74b80dade85ce91fbf8aa321fd3ab9a41511aed` · Documentation date 2026-11-26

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
- `Program.cs` defines student/admin and instructor/admin role policies. Endpoint authorization and service checks vary by route. `Core/Authorization/CourseAuthorization.cs` gates the three student workspace reads by ownership or enrollment and publication. `UserEndpoints.cs` references `IsAdmin`, with no matching registration found in `Program.cs`. Treat other routes as requiring individual review.
- `Services/Content/FileService.cs` writes bytes beneath the configured local filesystem root and stores relative paths and metadata in PostgreSQL (`FileAsset`). `Endpoints/FileEndpoints.cs` returns the service's file result directly with stored content type and original name. Its GET mapping has no explicit authorization requirement. Assignment upload and submit are separate operations.

## Coding judge

`Endpoints/CodingProblemEndpoints.cs` exposes problem-related operations. `Endpoints/JudgeSubmissionEndpoints.cs` and `Services/Submissions/ProblemSubmissionService.cs` implement submission creation, RabbitMQ publication of the persisted submission ID and single-submission retrieval. In the separate worker, `Services/RabbitMqConsumer.cs` dispatches to `SubmissionProcessor.cs`, which loads the submission and writes results. `JudgeService.cs` and `DockerRunner.cs` handle compilation and test execution using language images under `Docker/`.

The pipeline is implemented in source and remains unfinished as an end-to-end feature. API polling has a terminal-state predicate that is always true, and frontend polling checks `pending` while the backend starts at `Queued`. The GET service looks up submissions by ID without a caller filter. Course-level problem listing and submission history have empty frontend adapters. See [FRONTEND_MAP.md](FRONTEND_MAP.md).

## Testing

`Backend/Backend.Api.Tests/README.md` describes the database-free suite and the opt-in PostgreSQL suite. `Integration/WorkspaceApiFactory.cs` hosts the actual API and tests authenticate through JWT login. The integration suite uses an explicitly configured dedicated database, migrated schema and isolated fixtures. Its scope is the three workspace read routes, including authorization, visibility, paging and recent access. [PROJECT_STATUS.md](../../PROJECT_STATUS.md) records earlier runs. This documentation review did not rerun the application test suites or exercise RabbitMQ/Docker.

## OpenAPI export

The API uses built-in ASP.NET Core OpenAPI (`AddOpenApi`, `MapOpenApi`) and Scalar (`MapScalarApiReference`). The Development profile runs the database seeder before exposing either endpoint, so provide a migrated local PostgreSQL database suitable for development seeding. From the repository root, run the first command and then export from another terminal.

```powershell
dotnet run --project Backend/Backend.Api --launch-profile http
curl.exe --fail --silent --show-error http://localhost:5039/openapi/v1.json --output openapi.json
```

Scalar is available at `http://localhost:5039/scalar/v1`. Use the document as a route and schema reference. It covers runtime-mapped endpoints, including Development routes. `Core/Helpers/BearerSecuritySchemeTransformer.cs` adds a bearer requirement to every documented operation, including public operations. Handlers returning generic `IResult` may have incomplete response metadata. Confirm status codes, authorization and antiforgery behavior against the handlers. No dedicated build-time exporter was found.

The API built successfully. A Development host against disposable PostgreSQL returned HTTP 200 and parseable OpenAPI 3.1.1 JSON with 83 paths, 67 component schemas and a Bearer security scheme. Verification covered generation and JSON parsing. Scalar rendering and downstream client generation were outside this check.
