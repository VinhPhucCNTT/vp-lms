using System.Diagnostics;
using Backend.Judge.Contracts;
using Backend.JudgeWorker.Configuration;
using Backend.Persistence.Data;
using Backend.Persistence.Judge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backend.JudgeWorker.Services;

public interface ISubmissionProcessor
{
    Task<bool> ProcessAsync(JudgeSubmissionMessage delivery, CancellationToken ct);
}

internal sealed class SubmissionProcessor(
    IDbContextFactory<AppDbContext> dbFactory, IJudgeService judge, IOptions<JudgeLifecycleLimits> limits) : ISubmissionProcessor
{
    public async Task<bool> ProcessAsync(JudgeSubmissionMessage delivery, CancellationToken ct)
    {
        if (!delivery.HasValidIdentity)
            return false;

        var lifecycle = new ProblemSubmissionLifecycle(dbFactory, limits.Value);
        var started = Stopwatch.GetTimestamp();
        var claim = await lifecycle.ClaimAsync(delivery.SubmissionId, delivery.DispatchToken, ct);
        if (claim is null)
            return false;

        var result = await judge.JudgeAsync(claim, started, ct);
        // Ctrl+C cancels execution. Cleanup and a bounded final write still need their own time.
        using var finalization = new CancellationTokenSource(JudgeOptions.FinalizationReserve);
        return await lifecycle.FinalizeAsync(delivery.SubmissionId, delivery.DispatchToken,
            result.Status, result.Outcomes, finalization.Token);
    }
}
