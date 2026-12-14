using System.Data;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Api.Services.Judge;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Judge;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Content;

public interface ICodingProblemService
{
    Task<CodingProblemResponse?> GetAsync(long activityId, CancellationToken ct);
}

public sealed class CodingProblemService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUser,
    SqidsEncoder<long> sqids, IConfiguration? configuration = null, IJudgePublisher? publisher = null) : ICodingProblemService
{
    public async Task<CodingProblemResponse?> GetAsync(long activityId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var problem = await StudentCodingProblemAccess.Query(db, currentUser.UserId)
            .Where(problem => problem.ActivityId == activityId)
            .Select(problem => new
            {
                problem.Id,
                problem.Activity.Title,
                problem.Activity.Module.CourseId,
                problem.ProblemStatementMarkdown,
                problem.ConstraintsMarkdown,
                problem.Difficulty,
                problem.TimeLimitMs,
                problem.MemoryLimitMb,
                problem.AvailableFrom,
                problem.AvailableUntil
            })
            .SingleOrDefaultAsync(ct);
        if (problem is null)
            return null;

        var examples = await db.ProblemTestCases.AsNoTracking()
            .Where(test => test.ProblemId == problem.Id && test.IsVisible)
            .OrderBy(test => test.OrderIndex)
            .Select(test => new { test.Id, test.Input, test.ExpectedOutput })
            .ToArrayAsync(ct);
        var profiles = await db.CompilerProfiles.AsNoTracking()
            .Where(profile => profile.ProblemId == problem.Id)
            .Where(TrustedCompilerProfiles.Eligible)
            .OrderBy(profile => profile.Id)
            .Select(profile => new { profile.Id, profile.Name, profile.Compiler.Language })
            .ToArrayAsync(ct);

        var window = new CodingSubmissionWindow(problem.AvailableFrom, problem.AvailableUntil);
        var checkedAt = await JudgeDatabaseClock.ReadUtcAsync(db, ct);
        return new CodingProblemResponse(sqids.Encode(activityId), sqids.Encode(problem.CourseId), problem.Title,
            problem.ProblemStatementMarkdown, problem.ConstraintsMarkdown, problem.Difficulty.ToString(),
            problem.TimeLimitMs, problem.MemoryLimitMb,
            examples.Select(test => new ProblemTestCaseResponse(sqids.Encode(test.Id), test.Input, test.ExpectedOutput)).ToArray(),
            profiles.Select(profile => new CompilerProfileResponse(sqids.Encode(profile.Id), profile.Name, profile.Language.ToString())).ToArray(),
            publisher is not null, publisher is not null && configuration?.GetValue<bool>("JudgeIntegration:NativeEnabled") == true,
            problem.AvailableFrom, problem.AvailableUntil, window.StateAt(checkedAt).ToString(), checkedAt);
    }
}
