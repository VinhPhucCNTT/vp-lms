using System.Text.Json;

namespace Backend.Api.Core.Types;

public sealed record CodingDraftRequest(Guid? CreationOperationId, string? Title, string? Statement,
    string? Constraints, string? Difficulty, string? ExpectedRevision, string?[]? Languages = null);
public sealed record CodingCasesRequest(string? ExpectedRevision, CodingCaseInput?[]? Cases);
public sealed record CodingCaseInput(string? Id, string? Input, string? ExpectedOutput, bool? IsVisible);
public sealed record CodingPublicationRequest(bool? IsPublished, string? ExpectedRevision);
public sealed record CodingAvailabilityRequest(string? ExpectedRevision, JsonElement AvailableFrom, JsonElement AvailableUntil);
public sealed record ManagedCodingCase(string Id, string Input, string ExpectedOutput, bool IsVisible);
public sealed record CodingProblemSummary(string Id, string CourseId, string ModuleId, string CourseTitle,
    string ModuleTitle, string Title, string Difficulty, bool IsPublished);
public sealed record ManagedCodingProblem(string Id, string CourseId, string ModuleId, string Title,
    string Statement, string? Constraints, string Difficulty, int TimeLimitMs, int MemoryLimitMb,
    bool IsPublished, bool HasRetainedSubmissions, bool ParentsPublished, string Revision,
    CompilerProfileResponse[] Profiles, ManagedCodingCase[] Cases, string? PublicationIssue,
    DateTime? AvailableFrom, DateTime? AvailableUntil);
