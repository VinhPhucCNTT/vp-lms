using Backend.Api.Core.Authorization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Persistence.Data;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Submissions;

public interface IProblemSubmissionService
{
    Task<ProblemSubmissionResponse?> GetAsync(long? activityId, long submissionId, CancellationToken ct);
    Task<Error> ValidateSubmitAsync(long activityId, long profileId, string? source, CancellationToken ct);
}

public sealed class ProblemSubmissionService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUser,
    SqidsEncoder<long> sqids) : IProblemSubmissionService
{
    internal const string UnavailableCode = "judge.execution_unavailable";
    internal const string NotFoundCode = "judge.not_found";

    public async Task<ProblemSubmissionResponse?> GetAsync(long? activityId, long submissionId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var studentId = currentUser.UserId;
        var problems = StudentCodingProblemAccess.Query(db, studentId);
        if (activityId.HasValue)
            problems = problems.Where(problem => problem.ActivityId == activityId.Value);

        var submission = await (from row in db.ProblemSubmissions.AsNoTracking()
            join problem in problems on row.ProblemId equals problem.Id
            where row.Id == submissionId && row.UserId == studentId
            select new { row.Id, row.ProblemId, row.ProfileId, row.SubmittedCode, row.Status, problem.ActivityId })
            .SingleOrDefaultAsync(ct);
        if (submission is null)
            return null;

        var profile = await db.CompilerProfiles.AsNoTracking()
            .Where(profile => profile.Id == submission.ProfileId && profile.ProblemId == submission.ProblemId)
            .Select(profile => new { profile.Id, profile.Name, profile.Compiler.Language })
            .SingleOrDefaultAsync(ct);

        var cases = await db.ProblemTestCases.AsNoTracking()
            .Where(test => test.ProblemId == submission.ProblemId)
            .OrderBy(test => test.OrderIndex)
            .Select(test => new
            {
                test.Id,
                test.IsVisible,
                Result = db.ProblemTestResults
                    .Where(result => result.SubmissionId == submission.Id && result.TestCaseId == test.Id)
                    .OrderByDescending(result => result.Id)
                    .Select(result => new
                    {
                        result.IsAccepted,
                        Stdout = test.IsVisible && result.HasStudentDiagnostics ? result.RuntimeOutput : null,
                        Diagnostic = test.IsVisible && result.HasStudentDiagnostics ? result.RuntimeError : null
                    })
                    .FirstOrDefault()
            })
            .ToArrayAsync(ct);

        return new ProblemSubmissionResponse(sqids.Encode(submission.Id), sqids.Encode(submission.ActivityId), submission.SubmittedCode,
            profile is null ? null : new CompilerProfileResponse(sqids.Encode(profile.Id), profile.Name, profile.Language.ToString()),
            StudentJudgeResult.Status(submission.Status), StudentJudgeResult.Diagnostic(submission.Status),
            cases.Where(test => test.IsVisible).Select(test =>
                StudentJudgeResult.VisibleCase(sqids, test.Id, test.Result?.IsAccepted, test.Result?.Stdout, test.Result?.Diagnostic)).ToArray(),
            cases.Where(test => !test.IsVisible).Select(test =>
                new HiddenProblemTestResultResponse(StudentJudgeResult.Outcome(test.Result?.IsAccepted))).ToArray());
    }

    public async Task<Error> ValidateSubmitAsync(long activityId, long profileId, string? source, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var problemId = await StudentCodingProblemAccess.Query(db, currentUser.UserId)
            .Where(problem => problem.ActivityId == activityId)
            .Select(problem => (long?)problem.Id)
            .SingleOrDefaultAsync(ct);
        if (problemId is null)
            return new Error(NotFoundCode, "Coding problem not found.");

        if (StudentSourceCode.Validate(source) is { } sourceError)
            return sourceError;

        var validProfile = await db.CompilerProfiles.AsNoTracking()
            .Where(TrustedCompilerProfiles.Eligible)
            .AnyAsync(profile => profile.Id == profileId && profile.ProblemId == problemId.Value, ct);
        if (!validProfile)
            return new Error("judge.invalid_profile", "Select an available compiler profile for this problem.");

        return new Error(UnavailableCode, "Code judging is temporarily unavailable. No submission was created.");
    }
}
