using System.Diagnostics;
using Backend.Judge.Contracts;
using Backend.JudgeWorker.Configuration;
using Backend.Persistence.Data;
using Backend.Persistence.Judge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backend.JudgeWorker.Services;

public enum ProcessingResult { Finalized, Obsolete, Interrupted }

public interface ISubmissionProcessor
{
    Task<ProcessingResult> ProcessAsync(JudgeSubmissionMessage delivery, CancellationToken ct);
}

internal sealed class SubmissionProcessor(
    IDbContextFactory<AppDbContext> dbFactory, IJudgeService judge, IOptions<JudgeLifecycleLimits> limits) : ISubmissionProcessor
{
    public async Task<ProcessingResult> ProcessAsync(JudgeSubmissionMessage delivery, CancellationToken ct)
    {
        if (!delivery.HasValidIdentity)
            return ProcessingResult.Obsolete;

        var lifecycle = new ProblemSubmissionLifecycle(dbFactory, limits.Value);
        var started = Stopwatch.GetTimestamp();
        var claim = await lifecycle.ClaimAsync(delivery.SubmissionId, delivery.DispatchToken, ct);
        if (claim is null)
            return ProcessingResult.Obsolete;

        try
        {
            var result = await judge.JudgeAsync(claim, started, ct);
            using var finalization = new CancellationTokenSource(JudgeOptions.FinalizationReserve);
            return await lifecycle.FinalizeAsync(delivery.SubmissionId, delivery.DispatchToken,
                result.Status, result.Outcomes, finalization.Token, result.CompileDiagnostic)
                ? ProcessingResult.Finalized : ProcessingResult.Obsolete;
        }
        catch (Exception)
        {
            // Claim was committed. The running lease fences replay and permits stale recovery.
            return ProcessingResult.Interrupted;
        }
    }
}
