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
    Task<Result<AssessmentAttempt>> StartAsync(long activityId, CancellationToken ct = default);
    Task<Result<AssessmentAttempt>> GetAsync(long activityId, long attemptId, CancellationToken ct = default);
    Task<Result<AssessmentAttempt>> SubmitAsync(long activityId, long attemptId, CancellationToken ct = default);
    Task<Result<SavedAttemptAnswer>> SaveAnswerAsync(long activityId, long attemptId, long attemptQuestionId,
        JsonDocument? answer, DateTime? expectedAnsweredAt, CancellationToken ct = default);
}

public sealed class AssessmentAttemptService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUser,
    IQuestionSelectionService selection,
    IAssessmentGradingService grading) : IAssessmentAttemptService
{
    public async Task<Result<AssessmentAttempt>> StartAsync(long activityId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var studentId = currentUser.UserId;
        await using var transaction = await LockAsync(db, activityId, studentId, ct);
        var assessment = await StudentAssessmentAccess.Query(db, studentId)
            .SingleOrDefaultAsync(a => a.ActivityId == activityId, ct);
        if (assessment is null)
            return Result<AssessmentAttempt>.Failure(ResultError.NotFound, "Assessment not found.");
        if (RequiresPassword(assessment))
            return Result.Failure<AssessmentAttempt>("assessment.password_required", "This assessment requires a password.");

        var attempts = OwnAttempts(db, assessment.Id, studentId);
        var active = await attempts.Where(a => a.Status == AssessmentAttemptStatus.InProgress)
            .OrderByDescending(a => a.AttemptNumber).FirstOrDefaultAsync(ct);
        if (active is not null)
        {
            if (!CanParticipate(active))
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
            .Select(a => a.AttemptNumber).ToListAsync(ct);
        if (previous.Count >= assessment.MaxAttempts)
            return Result.Failure<AssessmentAttempt>("assessment.max_attempts", "The maximum number of attempts has been reached.");

        var selected = await selection.SelectForAttemptAsync(db, assessment.Id, ct);
        if (!selected.IsSuccess)
            return Result<AssessmentAttempt>.Failure(selected.Error!);

        var startedAt = DateTime.UtcNow;
        if (assessment.AvailableFrom is { } opens && startedAt < opens ||
            assessment.AvailableUntil is { } closes && startedAt >= closes)
            return Result.Failure<AssessmentAttempt>("assessment.closed", "The assessment is outside its start window.");

        var attempt = new AssessmentAttempt
        {
            Assessment = assessment,
            StudentId = studentId,
            AttemptNumber = previous.DefaultIfEmpty().Max() + 1,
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

    public async Task<Result<SavedAttemptAnswer>> SaveAnswerAsync(long activityId, long attemptId, long attemptQuestionId,
        JsonDocument? answer, DateTime? expectedAnsweredAt, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var studentId = currentUser.UserId;
        await using var transaction = await LockAsync(db, activityId, studentId, ct);
        var attempt = await FindAttemptAsync(db, activityId, attemptId, studentId, ct);
        var question = attempt?.Questions.SingleOrDefault(q => q.Id == attemptQuestionId);
        if (attempt is null || question is null)
            return Result.Failure<SavedAttemptAnswer>("notfound", "Assessment attempt question not found.");
        if (attempt.Status != AssessmentAttemptStatus.InProgress)
            return Result.Failure<SavedAttemptAnswer>("attempt.not_active", "This attempt is no longer editable.");
        if (RequiresPassword(attempt.Assessment) || !CanParticipate(attempt))
            return Result<SavedAttemptAnswer>.Failure(UnsupportedAttempt().Error!);

        var now = DateTime.UtcNow;
        if (IsExpired(attempt, now))
        {
            var result = await FinalizeAsync(db, attempt, now, ct);
            if (!result.IsSuccess)
                return Result<SavedAttemptAnswer>.Failure(result.Error!);
            await transaction.CommitAsync(ct);
            return Result.Failure<SavedAttemptAnswer>("attempt.expired", "The deadline passed. The saved answers were finalized.");
        }

        var content = SingleChoiceContract.ReadQuestion(question.AssessmentQuestion.QuestionData)!;
        var option = SingleChoiceContract.ReadAnswer(answer, content);
        if (option is null)
            return Result.Failure<SavedAttemptAnswer>("answer.invalid", "Select an available answer option.");

        var previous = question.Answer?.AnsweredAt;
        if (previous != expectedAnsweredAt)
        {
            // An interrupted request can be retried safely if its answer already arrived.
            if (previous is { } savedAt && option == SingleChoiceContract.ReadAnswer(question.Answer?.AnswerData, content))
                return Result.Success(new SavedAttemptAnswer(option, savedAt));
            return Result.Failure<SavedAttemptAnswer>("answer.conflict", "A newer answer is saved. Reload saved answers to continue.");
        }
        // PostgreSQL timestamps have microsecond precision. Return the exact stored version.
        var ticks = now.Ticks - now.Ticks % TimeSpan.TicksPerMicrosecond;
        if (previous is { } prior && ticks <= prior.Ticks)
            ticks = prior.Ticks + TimeSpan.TicksPerMicrosecond;
        var answeredAt = new DateTime(ticks, DateTimeKind.Utc);
        var normalized = SingleChoiceContract.WriteAnswer(option);
        if (question.Answer is null)
            question.Answer = new AttemptAnswer { AnswerData = normalized, AnsweredAt = answeredAt };
        else
        {
            question.Answer.AnswerData = normalized;
            question.Answer.AnsweredAt = answeredAt;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Success(new SavedAttemptAnswer(option, answeredAt));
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
        if (RequiresPassword(attempt.Assessment) || !CanParticipate(attempt))
            return UnsupportedAttempt();

        var now = DateTime.UtcNow;
        if (submit || IsExpired(attempt, now))
        {
            var result = await FinalizeAsync(db, attempt, now, ct);
            if (!result.IsSuccess)
                return result;
        }
        await transaction.CommitAsync(ct);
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
            .Include(a => a.Questions).ThenInclude(q => q.AssessmentQuestion)
            .Include(a => a.Questions).ThenInclude(q => q.Answer)
            .SingleOrDefaultAsync(ct);

    private static IQueryable<AssessmentAttempt> OwnAttempts(AppDbContext db, long assessmentId, long studentId) =>
        db.AssessmentAttempts.Where(a => a.AssessmentId == assessmentId && a.StudentId == studentId)
            .Include(a => a.Assessment)
            .Include(a => a.Questions).ThenInclude(q => q.AssessmentQuestion)
            .Include(a => a.Questions).ThenInclude(q => q.Answer);

    internal static bool CanParticipate(AssessmentAttempt attempt) =>
        attempt.Questions.Count > 0 && attempt.Questions.All(q =>
            q.AssessmentQuestion is { QuestionType: QuestionType.MultipleChoice } source &&
            source.AssessmentId == attempt.AssessmentId && !source.IsDeleted &&
            SingleChoiceContract.ReadQuestion(source.QuestionData) is not null);

    private static Result<AssessmentAttempt> UnsupportedAttempt() =>
        Result.Failure<AssessmentAttempt>("attempt.unsupported", "This attempt is unavailable in the single-choice flow.");

    private static bool IsExpired(AssessmentAttempt attempt, DateTime now) =>
        attempt.ExpiresAt is { } deadline && now >= deadline;

    internal static bool RequiresPassword(Assessment assessment) => !string.IsNullOrWhiteSpace(assessment.AccessPassword);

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
