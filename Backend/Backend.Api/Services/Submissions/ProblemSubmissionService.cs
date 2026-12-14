using Backend.Api.Services.Judge;
using Backend.Judge.Contracts;
using System.Data;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Api.Services.Content;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Submissions;

public sealed record DispatchReceipt(string SubmissionId, string Status, bool PublicationFailed);

public interface IProblemSubmissionService
{
    Task<ProblemSubmissionResponse?> GetAsync(long? activityId, long submissionId, CancellationToken ct);
    Task<Result<DispatchReceipt>> SubmitAsync(long activityId, long profileId, string? source, CancellationToken ct);
}

public sealed class ProblemSubmissionService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUser,
    SqidsEncoder<long> sqids, IJudgePublisher? publisher = null, IConfiguration? configuration = null) : IProblemSubmissionService
{
    internal const string UnavailableCode = "judge.execution_unavailable";
    internal const string NotFoundCode = "judge.not_found";
    internal const string ActiveSubmissionCode = "judge.active_submission";
    internal const string NotYetOpenCode = "judge.not_yet_open";
    internal const string ClosedCode = "judge.closed";

    public async Task<ProblemSubmissionResponse?> GetAsync(long? activityId, long submissionId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var studentId = currentUser.UserId;
        var problems = StudentCodingProblemAccess.Query(db, studentId);
        if (activityId.HasValue)
            problems = problems.Where(problem => problem.ActivityId == activityId.Value);

        var owned = from candidate in db.ProblemSubmissions.AsNoTracking()
                    join problem in problems on candidate.ProblemId equals problem.Id
                    where candidate.Id == submissionId && candidate.UserId == studentId
                    select new { Row = candidate, problem.ActivityId };

        if (await owned.AnyAsync(item => item.Row.Status == SubmissionStatus.Queued || item.Row.Status == SubmissionStatus.Running, ct))
            await new ProblemSubmissionLifecycle(dbFactory).RecoverExpiredAsync(studentId, submissionId, ct);

        // The verdict and case outcomes must come from the same committed snapshot.
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var submission = await owned.SingleOrDefaultAsync(ct);
        if (submission is null)
            return null;

        var row = submission.Row;
        var profile = await db.CompilerProfiles.AsNoTracking()
            .Where(profile => profile.Id == row.ProfileId && profile.ProblemId == row.ProblemId)
            .Select(profile => new { profile.Id, profile.Name, profile.Compiler.Language })
            .SingleOrDefaultAsync(ct);

        var cases = row.DispatchToken.HasValue
            ? await ReadCapturedCasesAsync(db, row, ct)
            : await ReadLegacyCasesAsync(db, row, ct);
        await snapshot.CommitAsync(ct);

        return new ProblemSubmissionResponse(sqids.Encode(row.Id), sqids.Encode(submission.ActivityId), row.SubmittedCode,
            profile is null ? null : new CompilerProfileResponse(sqids.Encode(profile.Id), profile.Name, profile.Language.ToString()),
            StudentJudgeResult.Status(row.Status), StudentJudgeResult.Diagnostic(row.Status,
                row.DispatchToken.HasValue && profile?.Language is ProgrammingLanguage.C or ProgrammingLanguage.Cpp
                    ? row.CompileError : null),
            cases.Where(test => test.Visible).Select(test =>
                StudentJudgeResult.VisibleCase(sqids, test.Id, test.Passed, test.Stdout, test.Diagnostic)).ToArray(),
            cases.Where(test => !test.Visible).Select(test =>
                new HiddenProblemTestResultResponse(StudentJudgeResult.Outcome(test.Passed))).ToArray());
    }

    public async Task<Result<DispatchReceipt>> SubmitAsync(long activityId, long profileId, string? source, CancellationToken ct)
    {
        if (publisher is null)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var validated = await ValidateAdmissionAsync(db, activityId, profileId, source, ct);
            if (!validated.IsSuccess)
                return Result.Failure<DispatchReceipt>(validated.Error!);
            var candidate = validated.Value!;
            var windowState = candidate.Window.StateAt(await JudgeDatabaseClock.ReadUtcAsync(db, ct));
            return Result.Failure<DispatchReceipt>(WindowError(windowState) ?? ExecutionUnavailable(NativeDisabled(candidate.Language)));
        }

        var admission = await AdmitAsync(activityId, profileId, source, ct);
        if (!admission.IsSuccess)
            return Result.Failure<DispatchReceipt>(admission.Error!);

        // Once admitted, finish dispatch bookkeeping even if the HTTP client disconnects.
        var durable = admission.Value!;
        var outcome = await publisher.PublishAsync(new JudgeSubmissionMessage(durable.SubmissionId, durable.DispatchToken));
        using var recordDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        JudgePublicationState? state;
        try
        {
            state = await new ProblemSubmissionLifecycle(dbFactory).RecordPublicationAsync(
                durable.SubmissionId, durable.DispatchToken, outcome, recordDeadline.Token);
        }
        catch (Exception error) when (error is System.Data.Common.DbException { IsTransient: true }
            or TimeoutException or OperationCanceledException)
        {
            // Admission committed; a lost database reply can hide a concurrent or committed transition.
            // Preserve the lookup ID and let the authorized read reconcile the lease.
            state = null;
        }
        return Result.Success(new DispatchReceipt(sqids.Encode(durable.SubmissionId),
            state is null ? "Unknown" : StudentJudgeResult.Status(state.Status), state?.FailedWhileQueued == true));
    }

    internal async Task<Result<JudgeAdmission>> AdmitAsync(long activityId, long profileId, string? source, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await CodingProblemLock.AcquireAsync(db, activityId, shared: true, ct);
        var validated = await ValidateAdmissionAsync(db, activityId, profileId, source, ct);
        if (!validated.IsSuccess)
            return Result.Failure<JudgeAdmission>(validated.Error!);
        var candidate = validated.Value!;
        if (NativeDisabled(candidate.Language))
        {
            var state = candidate.Window.StateAt(await JudgeDatabaseClock.ReadUtcAsync(db, ct));
            return Result.Failure<JudgeAdmission>(WindowError(state) ?? ExecutionUnavailable(nativeDisabled: true));
        }

        var (admission, windowState) = await new ProblemSubmissionLifecycle(dbFactory)
            .AdmitAsync(db, currentUser.UserId, candidate.ProblemId, profileId, source!, candidate.Window, ct);
        if (admission is null)
            return Result.Failure<JudgeAdmission>(WindowError(windowState) ??
                new Error(ActiveSubmissionCode, "You already have a submission being judged."));

        await transaction.CommitAsync(ct);
        return Result.Success(admission);
    }

    private static Error? WindowError(SubmissionWindowState state) => state switch
    {
        SubmissionWindowState.NotYetOpen => new(NotYetOpenCode, "This problem is not yet open for submissions."),
        SubmissionWindowState.Closed => new(ClosedCode, "This problem is closed for submissions."),
        _ => null
    };

    private bool NativeDisabled(ProgrammingLanguage language) =>
        language != ProgrammingLanguage.Python && configuration?.GetValue<bool>("JudgeIntegration:NativeEnabled") != true;

    private static Error ExecutionUnavailable(bool nativeDisabled) => new(UnavailableCode, nativeDisabled
        ? "C and C++ judging is temporarily unavailable. No submission was created."
        : "Code judging is temporarily unavailable. No submission was created.");

    private sealed record AdmissionCandidate(long ProblemId, ProgrammingLanguage Language, CodingSubmissionWindow Window);

    private async Task<Result<AdmissionCandidate>> ValidateAdmissionAsync(
        AppDbContext db, long activityId, long profileId, string? source, CancellationToken ct)
    {
        var problem = await StudentCodingProblemAccess.Query(db, currentUser.UserId)
            .Where(problem => problem.ActivityId == activityId)
            .Select(problem => new { problem.Id, problem.AvailableFrom, problem.AvailableUntil })
            .SingleOrDefaultAsync(ct);
        if (problem is null)
            return Result.Failure<AdmissionCandidate>(NotFoundCode, "Coding problem not found.");

        if (StudentSourceCode.Validate(source) is { } sourceError)
            return Result.Failure<AdmissionCandidate>(sourceError);

        var language = await db.CompilerProfiles.AsNoTracking()
            .Where(TrustedCompilerProfiles.Eligible)
            .Where(profile => profile.Id == profileId && profile.ProblemId == problem.Id)
            .Select(profile => (ProgrammingLanguage?)profile.Compiler.Language).SingleOrDefaultAsync(ct);
        if (language is null)
            return Result.Failure<AdmissionCandidate>("judge.invalid_profile", "Select an available compiler profile for this problem.");
        return Result.Success(new AdmissionCandidate(problem.Id, language.Value, new(problem.AvailableFrom, problem.AvailableUntil)));
    }

    private static Task<CaseRead[]> ReadCapturedCasesAsync(AppDbContext db, ProblemSubmission submission, CancellationToken ct) =>
        (from result in db.ProblemTestResults.AsNoTracking()
         where result.SubmissionId == submission.Id && result.CapturedOrder != null
         join current in db.ProblemTestCases.Where(test => test.ProblemId == submission.ProblemId && test.IsVisible)
            on result.TestCaseId equals current.Id into liveVisible
         from current in liveVisible.DefaultIfEmpty()
         let visible = result.CapturedVisible == true && current != null
         orderby result.CapturedOrder
         select new CaseRead(result.TestCaseId, visible, result.IsAccepted,
             visible && result.HasStudentDiagnostics ? result.RuntimeOutput : null,
             visible && result.HasStudentDiagnostics ? result.RuntimeError : null)).ToArrayAsync(ct);

    private static async Task<CaseRead[]> ReadLegacyCasesAsync(AppDbContext db, ProblemSubmission submission, CancellationToken ct)
    {
        var cases = await db.ProblemTestCases.AsNoTracking()
            .Where(test => test.ProblemId == submission.ProblemId)
            .OrderBy(test => test.OrderIndex)
            .Select(test => new
            {
                test.Id,
                test.IsVisible,
                Result = db.ProblemTestResults
                    .Where(result => result.SubmissionId == submission.Id && result.TestCaseId == test.Id && result.CapturedOrder == null)
                    .OrderByDescending(result => result.Id)
                    .Select(result => new
                    {
                        result.IsAccepted,
                        Stdout = test.IsVisible && result.HasStudentDiagnostics ? result.RuntimeOutput : null,
                        Diagnostic = test.IsVisible && result.HasStudentDiagnostics ? result.RuntimeError : null
                    })
                    .FirstOrDefault()
            }).ToArrayAsync(ct);
        return cases.Select(test => new CaseRead(test.Id, test.IsVisible, test.Result?.IsAccepted,
            test.Result?.Stdout, test.Result?.Diagnostic)).ToArray();
    }

    private sealed record CaseRead(long Id, bool Visible, bool? Passed, string? Stdout, string? Diagnostic);
}
