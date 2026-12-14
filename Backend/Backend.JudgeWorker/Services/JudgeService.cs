using System.Diagnostics;
using System.Text;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Types;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Microsoft.Extensions.Options;

namespace Backend.JudgeWorker.Services;

internal interface IJudgeService
{
    Task<JudgeResult> JudgeAsync(JudgeClaim claim, long claimStartedTimestamp, CancellationToken ct);
}

internal sealed class JudgeService(IDockerRunner runner, IOptions<JudgeOptions> settings,
    IOptions<JudgeLifecycleLimits> lifecycle, ILogger<JudgeService> logger) : IJudgeService
{
    private readonly JudgeOptions options = settings.Value;

    public async Task<JudgeResult> JudgeAsync(JudgeClaim claim, long claimStartedTimestamp, CancellationToken ct)
    {
        List<JudgeCaseOutcome> completed = [];
        if (!options.ValidLimits)
            return InfrastructureFailure("job-validation", "The worker limits are invalid.");
        if (!ValidClaim(claim))
            return InfrastructureFailure("claim-validation", "The captured claim is invalid.");

        // Starting the monotonic clock before ClaimAsync also charges time spent in PostgreSQL.
        var remainingLease = TimeSpan.FromSeconds(claim.RunningSeconds) - Stopwatch.GetElapsedTime(claimStartedTimestamp);
        var budget = remainingLease - JudgeOptions.CleanupBudget - JudgeOptions.FinalizationReserve;
        budget = budget < TimeSpan.FromMilliseconds(options.JobMilliseconds) ? budget : TimeSpan.FromMilliseconds(options.JobMilliseconds);
        if (budget <= TimeSpan.Zero)
            return InfrastructureFailure("job-budget", "The claim has insufficient time remaining.");

        var result = SubmissionStatus.Accepted;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(ct);
        job.CancelAfter(budget);
        var programLimit = TimeSpan.FromMilliseconds(Math.Min(claim.TimeLimitMs, options.MaxProgramMilliseconds));
        var memoryMb = Math.Min(claim.MemoryLimitMb, options.MemoryCeilingMb);
        var stage = "workspace-open";
        try
        {
            job.Token.ThrowIfCancellationRequested();
            await using var workspace = await runner.OpenAsync(claim.SourceCode, claim.ExecutionKind, job.Token);
            job.Token.ThrowIfCancellationRequested();
            stage = "case-execution";
            foreach (var test in claim.Cases)
            {
                job.Token.ThrowIfCancellationRequested();
                var execution = await workspace.RunAsync(test.Input, memoryMb, programLimit, job.Token);
                if (execution.Status == PythonCaseStatus.InfrastructureError)
                    return InfrastructureFailure(stage, "The runner reported an infrastructure failure.");

                var status = Classify(test, execution);
                if (result == SubmissionStatus.Accepted && status != SubmissionStatus.Accepted)
                    result = status;

                var passed = status == SubmissionStatus.Accepted;
                var disclose = test.IsVisible && !passed;
                completed.Add(new JudgeCaseOutcome(test.Id, passed, disclose,
                    disclose ? JudgeStudentDiagnostics.Sanitize(execution.Stdout) : null,
                    disclose ? RuntimeDiagnostic(execution, claim.ExecutionKind) : null));
                if (execution.CleanupUnconfirmed)
                    return InfrastructureFailure("container-cleanup", "Container removal was unconfirmed.");
            }
            stage = "workspace-cleanup";
        }
        catch (JudgeCompilationException error) when (stage == "workspace-open" && !job.IsCancellationRequested)
        {
            return new JudgeResult(SubmissionStatus.CompilationError, [], error.Diagnostic);
        }
        catch (Exception error)
        {
            var reason = error is JudgeInfrastructureException ? error.Message : error.GetType().Name;
            return InfrastructureFailure(stage, reason);
        }

        if (claim.ExecutionKind != JudgeExecutionKind.Python && job.IsCancellationRequested)
            return InfrastructureFailure("job-budget", "The compiled job did not finish within its budget.");
        return new JudgeResult(result, completed);

        JudgeResult InfrastructureFailure(string failureStage, string reason)
        {
            logger.LogWarning("Judge stopped at {Stage} after {CompletedCount}/{CaseCount} cases. Reason {Reason}",
                failureStage, completed.Count, claim.Cases.Count, reason);
            return new JudgeResult(SubmissionStatus.SystemError, completed);
        }
    }

    internal static bool OutputsEqual(string actual, string expected) =>
        string.Equals(actual.Replace("\r\n", "\n").Trim(), expected.Replace("\r\n", "\n").Trim(), StringComparison.Ordinal);

    private bool ValidClaim(JudgeClaim claim) =>
        Enum.IsDefined(claim.ExecutionKind) &&
        claim.SubmissionId > 0 && claim.TimeLimitMs > 0 && claim.MemoryLimitMb > 0 && claim.RunningSeconds is >= 1 and <= 3600 &&
        JudgeSource.Validate(claim.SourceCode) == JudgeSourceValidation.Valid &&
        claim.Cases.Count >= 1 && claim.Cases.Count <= Math.Min(64, lifecycle.Value.MaxTestCases) &&
        claim.Cases.Select(test => test.Id).Distinct().Count() == claim.Cases.Count &&
        claim.Cases.All(test => test.Id > 0 &&
            Encoding.UTF8.GetByteCount(test.Input) <= Math.Min(64 * 1024, lifecycle.Value.MaxCaseBytes) &&
            Encoding.UTF8.GetByteCount(test.ExpectedOutput) <= Math.Min(64 * 1024, lifecycle.Value.MaxCaseBytes));

    private static SubmissionStatus Classify(JudgeClaimCase test, PythonCaseResult result) => result.Status switch
    {
        PythonCaseStatus.TimedOut => SubmissionStatus.TimeLimitExceeded,
        PythonCaseStatus.OutputLimit => SubmissionStatus.RuntimeError,
        PythonCaseStatus.Exited when result.ExitCode != 0 => SubmissionStatus.RuntimeError,
        PythonCaseStatus.Exited when OutputsEqual(result.Stdout ?? "", test.ExpectedOutput) => SubmissionStatus.Accepted,
        _ => SubmissionStatus.WrongAnswer
    };

    private static string? RuntimeDiagnostic(PythonCaseResult result, JudgeExecutionKind kind)
    {
        var program = kind == JudgeExecutionKind.Python ? "The Python program" : "The program";
        return result.Status switch
        {
            PythonCaseStatus.TimedOut => $"{program} exceeded its time limit.",
            PythonCaseStatus.OutputLimit => $"{program} exceeded its output limit.",
            PythonCaseStatus.Exited when result.ExitCode != 0 => $"{program} exited with status {result.ExitCode}.",
            _ => null
        };
    }
}
