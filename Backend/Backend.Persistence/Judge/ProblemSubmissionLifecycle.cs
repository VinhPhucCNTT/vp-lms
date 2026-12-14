using System.Text;
using Backend.Persistence.Data;
using Backend.Persistence.Data.Configurations;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Judge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Backend.Persistence.Judge;

public sealed class ProblemSubmissionLifecycle
{
    private readonly IDbContextFactory<AppDbContext> dbFactory;
    private readonly JudgeLifecycleLimits limits;

    public ProblemSubmissionLifecycle(IDbContextFactory<AppDbContext> dbFactory, JudgeLifecycleLimits? limits = null)
    {
        this.dbFactory = dbFactory;
        this.limits = limits ?? new JudgeLifecycleLimits();
        this.limits.Validate();
    }

    // The API authorizes the student and resolves the activity and trusted profile before admission.
    public async Task<(JudgeAdmission? Admission, SubmissionWindowState State)> AdmitAsync(
        AppDbContext db, long studentId, long problemId, long profileId, string source,
        CodingSubmissionWindow window, CancellationToken ct)
    {
        await RecoverExpiredAsync(studentId, null, ct);
        // The API holds the activity lock. This sample defines admission time and starts the Queued lease.
        var now = await JudgeDatabaseClock.ReadUtcAsync(db, ct);
        var state = window.StateAt(now);
        if (state != SubmissionWindowState.Open)
            return (null, state);
        var submission = new ProblemSubmission
        {
            UserId = studentId, ProblemId = problemId, ProfileId = profileId,
            SubmittedCode = source, Status = SubmissionStatus.Queued, DispatchToken = Guid.NewGuid(),
            WorkExpiresAt = now.AddSeconds(limits.QueuedSeconds)
        };
        db.ProblemSubmissions.Add(submission);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: ProblemSubmissionConfiguration.OneActiveSubmissionIndex
        })
        {
            return (null, state);
        }

        return (new JudgeAdmission(submission.Id, submission.DispatchToken.Value), state);
    }

    public async Task<JudgePublicationState?> RecordPublicationAsync(long id, Guid token,
        JudgePublicationOutcome outcome, CancellationToken ct)
    {
        if (token == Guid.Empty)
            return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var candidate = db.ProblemSubmissions.Where(row => row.Id == id && row.DispatchToken == token);
        bool failed = outcome == JudgePublicationOutcome.Failed &&
            await SetSystemErrorAsync(candidate.Where(row => row.Status == SubmissionStatus.Queued), ct) == 1;
        return await candidate.Select(row => new JudgePublicationState(row.Id, row.Status, failed)).SingleOrDefaultAsync(ct);
    }

    public async Task<int> RecoverExpiredAsync(long studentId, long? submissionId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var active = db.ProblemSubmissions.Where(row => row.UserId == studentId &&
            (row.Status == SubmissionStatus.Queued || row.Status == SubmissionStatus.Running) &&
            row.WorkExpiresAt <= JudgeDatabaseClock.UtcNow());
        if (submissionId.HasValue)
            active = active.Where(row => row.Id == submissionId.Value);
        return await SetSystemErrorAsync(active, ct);
    }

    public async Task<JudgeClaim?> ClaimAsync(long id, Guid token, CancellationToken ct)
    {
        if (token == Guid.Empty)
            return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockAsync(db, id, token, SubmissionStatus.Queued, ct))
            return null;

        var queued = Lease(db, id, token, SubmissionStatus.Queued);
        var updated = await queued.ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Status, SubmissionStatus.Running)
            .SetProperty(row => row.WorkExpiresAt, row => JudgeDatabaseClock.UtcNow().AddSeconds(limits.RunningSeconds))
            .SetProperty(row => row.UpdatedAt, row => JudgeDatabaseClock.UtcNow()), ct);
        if (updated == 0)
            return null;

        var submission = await db.ProblemSubmissions.AsNoTracking().Where(row => row.Id == id)
            .Select(row => new
            {
                row.ProblemId, row.ProfileId,
                Source = JudgeDatabaseClock.Utf8Bytes(row.SubmittedCode) <= JudgeSource.MaxBytes ? row.SubmittedCode : null
            }).SingleAsync(ct);
        var problem = await db.CodingProblems.AsNoTracking().Where(row => row.Id == submission.ProblemId)
            .Select(row => new { row.TimeLimitMs, row.MemoryLimitMb }).SingleOrDefaultAsync(ct);
        var language = await db.CompilerProfiles.Where(TrustedCompilerProfiles.Eligible)
            .Where(profile => profile.Id == submission.ProfileId && profile.ProblemId == submission.ProblemId)
            .Select(profile => (ProgrammingLanguage?)profile.Compiler.Language).SingleOrDefaultAsync(ct);
        var executionKind = language switch
        {
            ProgrammingLanguage.Python => JudgeExecutionKind.Python,
            ProgrammingLanguage.C => JudgeExecutionKind.C17,
            ProgrammingLanguage.Cpp => JudgeExecutionKind.Cpp17,
            _ => (JudgeExecutionKind?)null
        };
        if (executionKind is null || problem is not { TimeLimitMs: > 0, MemoryLimitMb: > 0 } ||
            JudgeSource.Validate(submission.Source) != JudgeSourceValidation.Valid)
        {
            await AbandonClaimAsync(db, id, token, transaction, ct);
            return null;
        }

        var cases = await db.ProblemTestCases.AsNoTracking().Where(test => test.ProblemId == submission.ProblemId)
            .OrderBy(test => test.OrderIndex).Take(limits.MaxTestCases + 1)
            .Select(test => new
            {
                test.Id, test.OrderIndex, test.IsVisible,
                Input = JudgeDatabaseClock.Utf8Bytes(test.Input) <= limits.MaxCaseBytes ? test.Input : null,
                Expected = JudgeDatabaseClock.Utf8Bytes(test.ExpectedOutput) <= limits.MaxCaseBytes ? test.ExpectedOutput : null
            })
            .ToArrayAsync(ct);
        if (cases.Length == 0 || cases.Length > limits.MaxTestCases || cases.Any(test =>
            test.Input is null || Encoding.UTF8.GetByteCount(test.Input) > limits.MaxCaseBytes ||
            test.Expected is null || Encoding.UTF8.GetByteCount(test.Expected) > limits.MaxCaseBytes))
        {
            await AbandonClaimAsync(db, id, token, transaction, ct);
            return null;
        }

        db.ProblemTestResults.AddRange(cases.Select(test => new ProblemTestResult
        {
            SubmissionId = id, TestCaseId = test.Id, CapturedOrder = test.OrderIndex, CapturedVisible = test.IsVisible
        }));
        await db.SaveChangesAsync(ct);
        if (!await Lease(db, id, token, SubmissionStatus.Running).AnyAsync(ct))
            return null;

        await transaction.CommitAsync(ct);
        return new JudgeClaim(id, submission.Source!, problem!.TimeLimitMs, problem.MemoryLimitMb,
            cases.Select(test => new JudgeClaimCase(test.Id, test.OrderIndex, test.IsVisible, test.Input!, test.Expected!)).ToArray(),
            limits.RunningSeconds, executionKind.Value);
    }

    public async Task<bool> FinalizeAsync(long id, Guid token, SubmissionStatus status,
        IReadOnlyList<JudgeCaseOutcome> outcomes, CancellationToken ct, string? compileDiagnostic = null)
    {
        if (token == Guid.Empty || (compileDiagnostic is not null && status != SubmissionStatus.CompilationError))
            return false;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Take the row lock before evaluating the deadline. Recheck after the case writes.
        var running = Lease(db, id, token, SubmissionStatus.Running);
        if (!await LockAsync(db, id, token, SubmissionStatus.Running, ct) || !await running.AnyAsync(ct))
            return false;
        if (status == SubmissionStatus.CompilationError &&
            !await db.CompilerProfiles.Where(TrustedCompilerProfiles.Eligible)
                .AnyAsync(profile => (profile.Compiler.Language == ProgrammingLanguage.C ||
                    profile.Compiler.Language == ProgrammingLanguage.Cpp) &&
                    running.Any(row => row.ProfileId == profile.Id && row.ProblemId == profile.ProblemId), ct))
            return false;

        var captured = await db.ProblemTestResults.IgnoreQueryFilters()
            .Where(result => result.SubmissionId == id && result.CapturedOrder != null).ToArrayAsync(ct);
        if (captured.Any(result => result.IsDeleted))
            return false;

        var cases = captured.ToDictionary(result => result.TestCaseId);
        if (!JudgeVerdict.IsConsistent(status, cases.Count, outcomes) || outcomes.Any(outcome => !cases.ContainsKey(outcome.TestCaseId)))
            return false;

        var plannedIds = cases.Keys.ToArray();
        var visibleIds = await db.ProblemTestCases.Where(test => plannedIds.Contains(test.Id) && test.IsVisible)
            .Select(test => test.Id).ToArrayAsync(ct);
        foreach (var outcome in outcomes)
        {
            var result = cases[outcome.TestCaseId];
            result.IsAccepted = outcome.Passed;
            result.HasStudentDiagnostics = !outcome.Passed && outcome.HasStudentDiagnostics &&
                result.CapturedVisible == true && visibleIds.Contains(outcome.TestCaseId);
            if (result.HasStudentDiagnostics)
            {
                result.RuntimeOutput = JudgeStudentDiagnostics.Sanitize(outcome.Stdout);
                result.RuntimeError = JudgeStudentDiagnostics.Sanitize(outcome.RuntimeDiagnostic);
            }
        }

        await db.SaveChangesAsync(ct);
        var diagnostic = JudgeStudentDiagnostics.Sanitize(compileDiagnostic);
        var finalized = await running.ExecuteUpdateAsync(set =>
        {
            set.SetProperty(row => row.Status, status)
                .SetProperty(row => row.UpdatedAt, row => JudgeDatabaseClock.UtcNow());
            if (status == SubmissionStatus.CompilationError)
                set.SetProperty(row => row.CompileError, diagnostic);
        }, ct);
        if (finalized == 0)
            return false;

        await transaction.CommitAsync(ct);
        return true;
    }

    private static IQueryable<ProblemSubmission> Lease(AppDbContext db, long id, Guid token, SubmissionStatus status) =>
        db.ProblemSubmissions.Where(row => row.Id == id && row.DispatchToken == token &&
            row.Status == status && row.WorkExpiresAt > JudgeDatabaseClock.UtcNow());

    private static async Task<bool> LockAsync(AppDbContext db, long id, Guid token, SubmissionStatus status, CancellationToken ct)
    {
        var locked = await db.Database.SqlQuery<long>($"""
            SELECT id AS "Value" FROM problem_submissions
            WHERE id = {id} AND dispatch_token = {token} AND status = {status.ToString()} AND is_deleted = false
            FOR UPDATE
            """).ToListAsync(ct);
        return locked.Count == 1;
    }

    private static Task<int> SetSystemErrorAsync(IQueryable<ProblemSubmission> rows, CancellationToken ct) =>
        rows.ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, SubmissionStatus.SystemError)
            .SetProperty(row => row.UpdatedAt, row => JudgeDatabaseClock.UtcNow()), ct);

    private static async Task AbandonClaimAsync(AppDbContext db, long id, Guid token, IDbContextTransaction transaction,
        CancellationToken ct)
    {
        await SetSystemErrorAsync(db.ProblemSubmissions.Where(row =>
            row.Id == id && row.DispatchToken == token && row.Status == SubmissionStatus.Running), ct);
        await transaction.CommitAsync(ct);
    }
}
