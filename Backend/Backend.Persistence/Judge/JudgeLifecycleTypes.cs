using Backend.Persistence.Entities.Judge;

namespace Backend.Persistence.Judge;

public sealed record JudgeLifecycleLimits
{
    public int QueuedSeconds { get; init; } = 120;
    public int RunningSeconds { get; init; } = 45;
    public int MaxTestCases { get; init; } = 8;
    public int MaxCaseBytes { get; init; } = 16 * 1024;

    internal void Validate()
    {
        if (QueuedSeconds is < 1 or > 3600 || RunningSeconds is < 1 or > 3600 ||
            MaxTestCases is < 1 or > 64 || MaxCaseBytes is < 1 or > 64 * 1024)
            throw new ArgumentOutOfRangeException(nameof(JudgeLifecycleLimits));
    }
}

public enum JudgePublicationOutcome { Confirmed, Failed, Ambiguous }

public sealed record JudgeAdmission(long SubmissionId, Guid DispatchToken);
public sealed record JudgePublicationState(long SubmissionId, SubmissionStatus Status, bool FailedWhileQueued);
public sealed record JudgeClaim(long SubmissionId, string SourceCode, int TimeLimitMs, int MemoryLimitMb,
    IReadOnlyList<JudgeClaimCase> Cases, int RunningSeconds = 45, JudgeExecutionKind ExecutionKind = JudgeExecutionKind.Python);
public sealed record JudgeClaimCase(long Id, int Order, bool IsVisible, string Input, string ExpectedOutput);
public sealed record JudgeCaseOutcome(long TestCaseId, bool Passed,
    bool HasStudentDiagnostics = false, string? Stdout = null, string? RuntimeDiagnostic = null);

public static class JudgeVerdict
{
    public static bool IsConsistent(SubmissionStatus status, int plannedCount, IReadOnlyList<JudgeCaseOutcome> outcomes) =>
        plannedCount > 0 && outcomes.Count <= plannedCount &&
        outcomes.Select(outcome => outcome.TestCaseId).Distinct().Count() == outcomes.Count &&
        (status switch
        {
            SubmissionStatus.Accepted => outcomes.Count == plannedCount && outcomes.All(outcome => outcome.Passed),
            SubmissionStatus.WrongAnswer or SubmissionStatus.RuntimeError or SubmissionStatus.TimeLimitExceeded =>
                outcomes.Count == plannedCount && outcomes.Any(outcome => !outcome.Passed),
            SubmissionStatus.CompilationError => outcomes.Count == 0,
            SubmissionStatus.SystemError => true,
            _ => false
        });
}
