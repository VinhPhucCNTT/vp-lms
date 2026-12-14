namespace Backend.Api.Core.Types;

public sealed record CodingProblemResponse(
    string ActivityId, string CourseId, string Title, string ProblemStatementMarkdown, string? ConstraintsMarkdown,
    string Difficulty, int TimeLimitMs, int MemoryLimitMb, IReadOnlyList<ProblemTestCaseResponse> Examples,
    IReadOnlyList<CompilerProfileResponse> CompilerProfiles, bool ExecutionEnabled, bool NativeExecutionEnabled,
    DateTime? AvailableFrom, DateTime? AvailableUntil, string AvailabilityState, DateTime AvailabilityCheckedAt);

public sealed record ProblemTestCaseResponse(string Id, string Input, string ExpectedOutput);
