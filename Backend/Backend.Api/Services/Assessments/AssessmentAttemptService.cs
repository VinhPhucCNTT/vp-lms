using System.Data;
using System.Text.Json;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Api.Services.Assessments;

public interface IAssessmentAttemptService
{
    Task<Result<AssessmentAttempt>> StartAsync(long activityId, string? password, long? previousAttemptId,
        CancellationToken ct = default);
    Task<Result<AssessmentAttempt>> GetAsync(long activityId, long attemptId, CancellationToken ct = default);
    Task<Result<AssessmentAttempt>> SubmitAsync(long activityId, long attemptId, CancellationToken ct = default);
    Task<Result<SavedAttemptAnswer>> SaveAnswerAsync(long activityId, long attemptId, long attemptQuestionId,
        JsonDocument? answer, DateTime? expectedAnsweredAt, CancellationToken ct = default);
    Task<Result<AttemptQuestionFlagResponse>> SetFlagAsync(long activityId, long attemptId, long attemptQuestionId,
        bool isFlagged, CancellationToken ct = default);
}

public sealed class AssessmentAttemptService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUser,
    IQuestionSelectionService selection,
    IAssessmentGradingService grading) : IAssessmentAttemptService
{
    public async Task<Result<AssessmentAttempt>> StartAsync(long activityId, string? password,
        long? previousAttemptId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var studentId = currentUser.UserId;
        await using var transaction = await LockAsync(db, activityId, studentId, ct);
        await AssessmentSettingsLock.AcquireAsync(db, activityId, shared: true, ct);
        var assessment = await StudentAssessmentAccess.Query(db, studentId)
            .SingleOrDefaultAsync(a => a.ActivityId == activityId, ct);
        if (assessment is null)
            return Result<AssessmentAttempt>.Failure(ResultError.NotFound, "Assessment not found.");
        var attempts = OwnAttempts(db, assessment.Id, studentId);
        var active = await attempts.Where(a => a.Status == AssessmentAttemptStatus.InProgress)
            .OrderByDescending(a => a.AttemptNumber).FirstOrDefaultAsync(ct);
        if (active is not null)
        {
            if (!await CanParticipateAsync(db, active, ct))
                return UnsupportedAttempt();
            var now = DateTime.UtcNow;
            if (IsExpired(active, now))
            {
                var result = await FinalizeAsync(db, active, now, ct);
                if (!result.IsSuccess)
                    return result;
            }
            await transaction.CommitAsync(ct);
            return Result.Success(active);
        }

        var previous = await db.AssessmentAttempts
            .Where(a => a.AssessmentId == assessment.Id && a.StudentId == studentId)
            .OrderByDescending(a => a.AttemptNumber)
            .Select(a => new { a.Id, a.AttemptNumber }).ToListAsync(ct);
        if (previous.Count >= assessment.MaxAttempts)
            return Result.Failure<AssessmentAttempt>("assessment.max_attempts", "The maximum number of attempts has been reached.");
        var latest = previous.FirstOrDefault();
        // A new attempt after finalization requires acknowledgement of the latest result.
        // A retried start that finalized an expired attempt cannot create the next one by accident.
        if (latest?.Id != previousAttemptId)
            return Result.Failure<AssessmentAttempt>("assessment.attempt_changed", "The latest attempt has changed. Check the assessment before starting another attempt.");

        if (!IsInStartWindow(assessment, DateTime.UtcNow))
            return StartWindowClosed();

        if (AssessmentPassword.IsConfigured(assessment))
        {
            if (string.IsNullOrEmpty(password))
                return Result.Failure<AssessmentAttempt>("assessment.password_required", "Enter the assessment password.");
            if (!AssessmentPassword.Verify(assessment.AccessPasswordHash, password))
                return Result.Failure<AssessmentAttempt>("assessment.password_invalid", "The assessment password is incorrect.");
        }

        var selected = await selection.SelectForAttemptAsync(db, assessment.Id, ct);
        if (!selected.IsSuccess)
            return Result<AssessmentAttempt>.Failure(selected.Error!);

        var startedAt = DateTime.UtcNow;
        if (!IsInStartWindow(assessment, startedAt))
            return StartWindowClosed();

        var attempt = new AssessmentAttempt
        {
            Assessment = assessment,
            StudentId = studentId,
            AttemptNumber = (latest?.AttemptNumber ?? 0) + 1,
            StartedAt = startedAt,
            ExpiresAt = assessment.TimeLimitMinutes > 0 ? startedAt.AddMinutes(assessment.TimeLimitMinutes) : null,
            Status = AssessmentAttemptStatus.InProgress
        };
        foreach (var question in selected.Value!)
        {
            attempt.Questions.Add(new AttemptQuestion
            {
                AssessmentQuestionId = question.QuestionId,
                OrderIndex = question.OrderIndex,
                Points = question.Points
            });
        }
        db.AssessmentAttempts.Add(attempt);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Success(attempt);
    }

    public Task<Result<AssessmentAttempt>> GetAsync(long activityId, long attemptId, CancellationToken ct = default) =>
        ReadOrFinalizeAsync(activityId, attemptId, submit: false, ct);

    public Task<Result<AssessmentAttempt>> SubmitAsync(long activityId, long attemptId, CancellationToken ct = default) =>
        ReadOrFinalizeAsync(activityId, attemptId, submit: true, ct);

    public Task<Result<SavedAttemptAnswer>> SaveAnswerAsync(long activityId, long attemptId, long attemptQuestionId,
        JsonDocument? answer, DateTime? expectedAnsweredAt, CancellationToken ct = default) =>
        MutateQuestionAsync(activityId, attemptId, attemptQuestionId,
            (question, now) => ApplyAnswer(question, answer, expectedAnsweredAt, now), ct);

    public Task<Result<AttemptQuestionFlagResponse>> SetFlagAsync(long activityId, long attemptId, long attemptQuestionId,
        bool isFlagged, CancellationToken ct = default) =>
        MutateQuestionAsync(activityId, attemptId, attemptQuestionId, (question, _) =>
        {
            question.IsFlagged = isFlagged;
            return Result.Success(new AttemptQuestionFlagResponse(isFlagged));
        }, ct);

    private async Task<Result<T>> MutateQuestionAsync<T>(long activityId, long attemptId, long attemptQuestionId,
        Func<AttemptQuestion, DateTime, Result<T>> mutate, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var studentId = currentUser.UserId;
        await using var transaction = await LockAsync(db, activityId, studentId, ct);
        var attempt = await FindAttemptAsync(db, activityId, attemptId, studentId, ct);
        var question = attempt?.Questions.SingleOrDefault(q => q.Id == attemptQuestionId);
        if (attempt is null || question is null)
            return Result.Failure<T>("notfound", "Assessment attempt question not found.");
        if (attempt.Status != AssessmentAttemptStatus.InProgress)
            return Result.Failure<T>("attempt.not_active", "This attempt is no longer editable.");
        if (!await CanParticipateAsync(db, attempt, ct))
            return Result<T>.Failure(UnsupportedAttempt().Error!);

        var now = DateTime.UtcNow;
        if (IsExpired(attempt, now))
        {
            var result = await FinalizeAsync(db, attempt, now, ct);
            if (!result.IsSuccess)
                return Result<T>.Failure(result.Error!);
            await transaction.CommitAsync(ct);
            return Result.Failure<T>("attempt.expired", "The deadline passed. The saved answers were finalized.");
        }

        var updated = mutate(question, now);
        if (!updated.IsSuccess)
            return updated;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return updated;
    }

    private static Result<SavedAttemptAnswer> ApplyAnswer(AttemptQuestion question, JsonDocument? answer,
        DateTime? expectedAnsweredAt, DateTime now)
    {
        var source = question.AssessmentQuestion;
        var content = ParticipationQuestion.Read(source.QuestionType, source.QuestionData)!;
        var normalized = content.ReadAnswer(answer);
        if (normalized is null)
            return Result.Failure<SavedAttemptAnswer>("answer.invalid", "Invalid answer for this question.");

        SavedAttemptAnswer Acknowledge(DateTime version) =>
            new(normalized.SelectedOptionId, version, normalized.SelectedOptionIds, normalized.Text, normalized.Value);

        var previous = question.Answer?.AnsweredAt;
        if (previous != expectedAnsweredAt)
        {
            // An interrupted request can be retried safely if its answer already arrived.
            if (previous is { } savedAt && ParticipationQuestion.Equivalent(normalized, content.ReadAnswer(question.Answer?.AnswerData)))
                return Result.Success(Acknowledge(savedAt));
            return Result.Failure<SavedAttemptAnswer>("answer.conflict", "A newer answer is saved. Reload saved answers to continue.");
        }
        // PostgreSQL timestamps have microsecond precision. Return the exact stored version.
        var ticks = now.Ticks - now.Ticks % TimeSpan.TicksPerMicrosecond;
        if (previous is { } prior && ticks <= prior.Ticks)
            ticks = prior.Ticks + TimeSpan.TicksPerMicrosecond;
        var answeredAt = new DateTime(ticks, DateTimeKind.Utc);
        var data = ParticipationQuestion.WriteAnswer(normalized);
        if (question.Answer is null)
            question.Answer = new AttemptAnswer { AnswerData = data, AnsweredAt = answeredAt };
        else
        {
            question.Answer.AnswerData = data;
            question.Answer.AnsweredAt = answeredAt;
        }
        return Result.Success(Acknowledge(answeredAt));
    }

    private async Task<Result<AssessmentAttempt>> ReadOrFinalizeAsync(long activityId, long attemptId,
        bool submit, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var studentId = currentUser.UserId;
        await using var transaction = await LockAsync(db, activityId, studentId, ct);
        var attempt = await FindAttemptAsync(db, activityId, attemptId, studentId, ct);
        if (attempt is null)
            return Result<AssessmentAttempt>.Failure(ResultError.NotFound, "Assessment attempt not found.");
        if (attempt.Status != AssessmentAttemptStatus.InProgress)
            return Result.Success(attempt);
        if (!await CanParticipateAsync(db, attempt, ct))
            return UnsupportedAttempt();

        var now = DateTime.UtcNow;
        var finalized = submit || IsExpired(attempt, now);
        if (finalized)
        {
            var result = await FinalizeAsync(db, attempt, now, ct);
            if (!result.IsSuccess)
                return result;
        }
        await transaction.CommitAsync(ct);
        if (finalized)
        {
            // The attempt's aggregate now exists in committed state. Check current disclosure only
            // after commit so a visibility flag from before grading can't authorize a hidden score.
            attempt.Assessment.ShowResults = await StudentAssessmentAccess.Query(db, studentId)
                .AnyAsync(a => a.Id == attempt.AssessmentId && a.ShowResults, ct);
        }
        return Result.Success(attempt);
    }

    private async Task<Result<AssessmentAttempt>> FinalizeAsync(AppDbContext db, AssessmentAttempt attempt,
        DateTime now, CancellationToken ct)
    {
        var result = grading.Grade(attempt, now);
        if (!result.IsSuccess)
            return Result<AssessmentAttempt>.Failure(result.Error!);
        var expired = IsExpired(attempt, now);
        attempt.SubmittedAt = expired ? attempt.ExpiresAt : now;
        attempt.Status = expired ? AssessmentAttemptStatus.Expired : AssessmentAttemptStatus.Submitted;
        await db.SaveChangesAsync(ct);
        return Result.Success(attempt);
    }

    private static Task<AssessmentAttempt?> FindAttemptAsync(AppDbContext db, long activityId,
        long attemptId, long studentId, CancellationToken ct) =>
        db.AssessmentAttempts
            .Where(a => a.Id == attemptId && a.StudentId == studentId)
            .Where(a => StudentAssessmentAccess.Query(db, studentId)
                .Any(assessment => assessment.Id == a.AssessmentId && assessment.ActivityId == activityId))
            .Include(a => a.Assessment)
            .Include(a => a.Questions).ThenInclude(q => q.Answer)
            .SingleOrDefaultAsync(ct);

    private static IQueryable<AssessmentAttempt> OwnAttempts(AppDbContext db, long assessmentId, long studentId) =>
        db.AssessmentAttempts.Where(a => a.AssessmentId == assessmentId && a.StudentId == studentId)
            .Include(a => a.Assessment)
            .Include(a => a.Questions).ThenInclude(q => q.Answer);

    internal static async Task<bool> CanParticipateAsync(AppDbContext db, AssessmentAttempt attempt, CancellationToken ct)
    {
        // Load sources separately so the filter on a required source cannot hide its attempt question.
        var sourceIds = attempt.Questions.Select(q => q.AssessmentQuestionId).ToArray();
        var sources = await db.AssessmentQuestions.Where(q => sourceIds.Contains(q.Id))
            .ToDictionaryAsync(q => q.Id, ct);
        return sourceIds.Length > 0 && attempt.Questions.All(q =>
            sources.TryGetValue(q.AssessmentQuestionId, out var source) &&
            source.AssessmentId == attempt.AssessmentId && !source.IsDeleted &&
            q.Points > 0 && ParticipationQuestion.Read(source.QuestionType, source.QuestionData) is not null);
    }

    private static Result<AssessmentAttempt> UnsupportedAttempt() =>
        Result.Failure<AssessmentAttempt>("attempt.unsupported", "This attempt contains a question that is no longer available or valid.");

    private static bool IsInStartWindow(Assessment assessment, DateTime now) =>
        (assessment.AvailableFrom is not { } opens || now >= opens) &&
        (assessment.AvailableUntil is not { } closes || now < closes);

    private static Result<AssessmentAttempt> StartWindowClosed() =>
        Result.Failure<AssessmentAttempt>("assessment.closed", "The assessment is outside its start window.");

    private static bool IsExpired(AssessmentAttempt attempt, DateTime now) =>
        attempt.ExpiresAt is { } deadline && now >= deadline;

    private static async Task<IDbContextTransaction> LockAsync(AppDbContext db, long activityId,
        long studentId, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var key = FormattableString.Invariant($"vp-lms:assessment:{activityId}:{studentId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }
}
