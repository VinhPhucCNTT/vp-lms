using System.Data;
using AutoMapper;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Api.Services.Common;
using Backend.Api.Services.Courses;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Content;

public interface IAssessmentService
{
    public Task<Assessment?> GetAsync(long activityId, CancellationToken ct = default);

    public Task<AssessmentResponse?> GetDtoByIdAsync(long activityId, CancellationToken ct = default);

    public Task<List<AssessmentListResponse>> QueryAsync(CancellationToken ct = default);

    public Task<AssessmentResponse> CreateAsync(long moduleId, AssessmentRequest request, CancellationToken ct = default);

    public Task<AssessmentResponse?> UpdateAsync(long assessmentId, AssessmentRequest request, CancellationToken ct = default);

    public Task<Result<bool>> SetPublishStatusAsync(long activityId, bool isPublished, CancellationToken ct = default);

    public Task<Result<AssessmentPasswordStatus>> GetPasswordStatusAsync(long activityId, CancellationToken ct = default);

    public Task<Result<AssessmentPasswordStatus>> SetPasswordAsync(long activityId, string password, CancellationToken ct = default);
}

public class AssessmentService(
    IDbContextFactory<AppDbContext> dbFactory,
    IMapper mapper,
    CurrentUserService currentUserService,
    SqidsEncoder<long> sqidsEncoder,
    IQuestionSelectionService selection) : IAssessmentService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory = dbFactory;
    private readonly IMapper _mapper = mapper;
    private readonly CurrentUserService _currentUserService = currentUserService;
    private readonly SqidsEncoder<long> _sqidsEncoder = sqidsEncoder;

    public async Task<Assessment?> GetAsync(long activityId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.Assessments
            .Where(a => a.ActivityId == activityId)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<AssessmentResponse?> GetDtoByIdAsync(long activityId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var userId = _currentUserService.UserId;
        var assessment = await StudentAssessmentAccess.Query(db, userId)
            .AsNoTracking()
            .Where(a => a.ActivityId == activityId)
            .Include(a => a.Activity)
            .FirstOrDefaultAsync(ct);

        if (assessment is null)
            return null;
        var attempts = await OwnAttempts(db, assessment.Id, userId).ToListAsync(ct);
        var latest = attempts.FirstOrDefault();
        var latestCompleted = attempts.FirstOrDefault(a => a.Status != AssessmentAttemptStatus.InProgress);
        var participation = await GetParticipationAsync(db, assessment, latest, ct);
        return new AssessmentResponse(
            _mapper.Map<ActivityDetailResponse>(assessment.Activity) with
                { Id = _sqidsEncoder.Encode(assessment.ActivityId) },
                ToInfo(assessment),
                attempts.Count,
                latest?.Status.ToString(),
                latest is null ? null : _sqidsEncoder.Encode(latest.Id),
                participation.Unavailable,
                AssessmentPassword.IsConfigured(assessment),
                latestCompleted is null ? null : _sqidsEncoder.Encode(latestCompleted.Id),
                participation.Count, participation.Points);
    }

    public async Task<List<AssessmentListResponse>> QueryAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        // Use one committed snapshot for disclosure settings, attempt status, and scores.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var userId = _currentUserService.UserId;
        var assessments = await StudentAssessmentAccess.Query(db, userId)
            .AsNoTracking()
            .Include(x => x.Activity)
            .OrderBy(a => a.ActivityId)
            .ToListAsync(ct);

        var result = new List<AssessmentListResponse>(assessments.Count);
        foreach (var assessment in assessments)
        {
            var attempts = await OwnAttempts(db, assessment.Id, userId).ToListAsync(ct);
            var best = assessment.ShowResults ? attempts
                .Where(a => a.Status != AssessmentAttemptStatus.InProgress && a.TotalScore.HasValue)
                .OrderByDescending(a => a.TotalScore).FirstOrDefault() : null;
            decimal? bestMaxScore = best is null ? null : await db.AttemptQuestions
                .Where(q => q.AttemptId == best.Id).SumAsync(q => q.Points, ct);
            var latestAttempt = attempts.FirstOrDefault();
            var latestCompleted = attempts.FirstOrDefault(a => a.Status != AssessmentAttemptStatus.InProgress);
            var participation = await GetParticipationAsync(db, assessment, latestAttempt, ct);

            result.Add(new AssessmentListResponse(
                _mapper.Map<ActivityResponse>(assessment.Activity),
                ToInfo(assessment),
                participation.Count,
                attempts.Count,
                best?.TotalScore,
                bestMaxScore,
                latestAttempt?.Status.ToString(),
                latestAttempt is null ? null : _sqidsEncoder.Encode(latestAttempt.Id),
                participation.Unavailable,
                AssessmentPassword.IsConfigured(assessment), latestCompleted is null ? null : _sqidsEncoder.Encode(latestCompleted.Id),
                participation.Points));
        }

        await transaction.CommitAsync(ct);
        return result;
    }

    private static IQueryable<AssessmentAttempt> OwnAttempts(AppDbContext db, long assessmentId, long studentId) =>
        db.AssessmentAttempts.AsNoTracking()
            .Where(a => a.AssessmentId == assessmentId && a.StudentId == studentId)
            .OrderByDescending(a => a.AttemptNumber);

    private async Task<(int Count, decimal? Points, string? Unavailable)> GetParticipationAsync(AppDbContext db, Assessment assessment,
        AssessmentAttempt? latest, CancellationToken ct)
    {
        if (latest?.Status == AssessmentAttemptStatus.InProgress)
        {
            var active = await db.AssessmentAttempts
                .Include(a => a.Questions)
                .SingleOrDefaultAsync(a => a.Id == latest.Id, ct);
            var valid = active is not null && await AssessmentAttemptService.CanParticipateAsync(db, active, ct);
            return (active?.Questions.Count ?? 0, active?.Questions.Sum(q => q.Points),
                valid ? null : "This attempt contains a question that is no longer available or valid.");
        }
        var plan = await selection.GetPlanAsync(db, assessment.Id, ct);
        return (plan.Value?.QuestionCount ?? 0, plan.Value?.AvailablePoints, plan.Error?.Message);
    }

    private static AssessmentInfo ToInfo(Assessment assessment) => new(
        assessment.Description,
        assessment.TimeLimitMinutes > 0
            ? (int)Math.Ceiling(assessment.TimeLimitMinutes)
            : null,
        assessment.MaxAttempts,
        assessment.AvailableFrom,
        assessment.AvailableUntil,
        assessment.ShowResults);

    public async Task<AssessmentResponse> CreateAsync(long moduleId, AssessmentRequest request, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var activity = await ActivityService.CreateActivityAsync(db, moduleId, request.ActivityInfo, ActivityType.Assessment, ct);
        var assessment = new Assessment
        {
            ActivityId = activity.Id,
            Description = request.Info.Description ?? "",
            TimeLimitMinutes = request.Info.TimeLimitMinutes ?? 0,
            MaxAttempts = request.Info.MaxAttempts,
            AvailableFrom = request.Info.AvailableFrom,
            AvailableUntil = request.Info.AvailableUntil,
            ShowResults = request.Info.ShowResults,
        };

        db.Assessments.Add(assessment);
        await db.SaveChangesAsync(ct);
        return new AssessmentResponse(
            _mapper.Map<ActivityDetailResponse>(activity),
            _mapper.Map<AssessmentInfo>(assessment)
        );
    }

    public async Task<AssessmentResponse?> UpdateAsync(long assessmentId, AssessmentRequest request, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var assessment = await db.Assessments.FirstOrDefaultAsync(a => a.Id == assessmentId, ct);
        if (assessment is null)
            return null;

        var activity = await ActivityService.UpdateActivityAsync(db, assessment.ActivityId, request.ActivityInfo);

        assessment.Description = request.Info.Description ?? "";
        assessment.TimeLimitMinutes = request.Info.TimeLimitMinutes ?? 0;
        assessment.MaxAttempts = request.Info.MaxAttempts;
        assessment.AvailableFrom = request.Info.AvailableFrom;
        assessment.AvailableUntil = request.Info.AvailableUntil;
        assessment.ShowResults = request.Info.ShowResults;

        db.Assessments.Update(assessment);
        await db.SaveChangesAsync(ct);
        return new AssessmentResponse(
            _mapper.Map<ActivityDetailResponse>(activity),
            _mapper.Map<AssessmentInfo>(assessment)
        );
    }

    // public async Task<List<QuestionResponse>?> SetQuestionsAsync(long assessmentId, List<QuestionRequest> requests)
    // {
    //     using var db = await _dbFactory.CreateDbContextAsync();
    //     var assessment = await db.Assessments.FirstOrDefaultAsync(a => a.Id == assessmentId);
    //     if (assessment is null)
    //         return null;
    //
    //     List<QuestionResponse> questions = [];
    //     foreach (var request in requests)
    //     {
    //         long questionId = _sqidsEncoder.Decode(request.Id).SingleOrDefault();
    //         AssessmentQuestion? question;
    //
    //         if (questionId == default)
    //         {
    //             question = new AssessmentQuestion
    //             {
    //                 AssessmentId = assessment.Id,
    //                 QuestionType = request.QuestionType,
    //                 QuestionTextMarkdown = request.QuestionTextMarkdown,
    //                 Points = request.Points,
    //                 OrderIndex = request.OrderIndex,
    //                 QuestionDataJson = request.QuestionDataJson
    //             };
    //             db.AssessmentQuestions.Add(question);
    //         }
    //         else
    //         {
    //             question = await db.AssessmentQuestions.FirstOrDefaultAsync(q => q.Id == questionId);
    //             if (question is null)
    //                 continue;
    //
    //             question.AssessmentId = assessment.Id;
    //             question.QuestionType = request.QuestionType;
    //             question.QuestionTextMarkdown = request.QuestionTextMarkdown;
    //             question.Points = request.Points;
    //             question.OrderIndex = request.OrderIndex;
    //             question.QuestionDataJson = request.QuestionDataJson;
    //
    //             db.AssessmentQuestions.Update(question);
    //         }
    //
    //         questions.Add(new QuestionResponse(
    //             _sqidsEncoder.Encode(question.Id),
    //             question.QuestionType,
    //             question.QuestionTextMarkdown,
    //             question.Points,
    //             question.OrderIndex,
    //             question.QuestionDataJson
    //         ));
    //     }
    //
    //     await db.SaveChangesAsync();
    //     return questions;
    // }
    //
    // public async Task<AssessmentAttemptResponse?> GetLatestAttemptAsync(long assessmentId)
    // {
    //     using var db = await _dbFactory.CreateDbContextAsync();
    //     var currentUserId = _currentUserService.UserId;
    //     return await db.AssessmentAttempts
    //         .AsNoTracking()
    //         .Where(a => a.AssessmentId == assessmentId && a.UserId == currentUserId)
    //         .OrderByDescending(a => a.AttemptNumber)
    //         .Select(a => new AssessmentAttemptResponse(
    //             _sqidsEncoder.Encode(a.Id),
    //             a.StartedAt,
    //             a.SubmittedAt,
    //             a.TotalScore,
    //             a.IsPassed,
    //             a.AttemptNumber
    //         )).FirstOrDefaultAsync();
    // }
    //
    // public async Task<List<AssessmentAttemptResponse>> GetAttemptsAsync(long assessmentId)
    // {
    //     using var db = await _dbFactory.CreateDbContextAsync();
    //     var currentUserId = _currentUserService.UserId;
    //     return await db.AssessmentAttempts
    //         .AsNoTracking()
    //         .Where(a => a.AssessmentId == assessmentId && a.UserId == currentUserId)
    //         .OrderByDescending(a => a.AttemptNumber)
    //         .Select(a => new AssessmentAttemptResponse(
    //             _sqidsEncoder.Encode(a.Id),
    //             a.StartedAt,
    //             a.SubmittedAt,
    //             a.TotalScore,
    //             a.IsPassed,
    //             a.AttemptNumber
    //         )).ToListAsync();
    // }

    // PLACEHOLDER
    // public async Task<AssessmentAttemptResponse?> StartAttemptAsync(long assessmentId)
    // {
    //     using var db = await _dbFactory.CreateDbContextAsync();
    //     var assessment = await db.Assessments.FirstOrDefaultAsync(a => a.Id == assessmentId);
    //     if (assessment is null)
    //         return null;
    //
    //     // TODO: Figure out what to do if there is multiple unfinished attempts (bug)
    //     // Frontend warns?
    //     var currentUserId = _currentUserService.UserId;
    //     var previousAttempts = db.AssessmentAttempts
    //         .Where(a => a.AssessmentId == assessment.Id && a.UserId == currentUserId)
    //         .OrderByDescending(a => a.AttemptNumber);
    //     var previousAttempt = await previousAttempts.FirstOrDefaultAsync();
    //     if (previousAttempt is not null && previousAttempt.IsPassed is null)
    //         return null; // There is an ongoing attempt, frontend should prevent this
    //
    //     var attempt = new AssessmentAttempt
    //     {
    //         AssessmentId = assessmentId,
    //         UserId = currentUserId,
    //         AttemptNumber = await previousAttempts.CountAsync() + 1
    //     };
    //     db.AssessmentAttempts.Add(attempt);
    //     await db.SaveChangesAsync();
    //     return new AssessmentAttemptResponse(
    //         _sqidsEncoder.Encode(attempt.Id),
    //         attempt.StartedAt,
    //         null,
    //         null,
    //         null,
    //         attempt.AttemptNumber
    //     );
    // }

    // public async Task<AssessmentAttemptResponse?> SubmitAttemptAsync(long assessmentId, AssessmentAttemptResponse request) { }

    // public async Task GradeAttemptAsync() { }

    // public async Task GetAssessmentStatsAsync() { }

    public async Task<Result<bool>> SetPublishStatusAsync(long activityId, bool isPublished, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var activity = await db.CourseActivities.FirstOrDefaultAsync(r => r.Type == ActivityType.Assessment && r.Id == activityId, ct);
        if (activity is null)
            return Result<bool>.Failure(ActivityErrors.NotFound);

        activity.IsPublished = isPublished;
        await db.SaveChangesAsync(ct);

        return Result<bool>.Success(activity.IsPublished);
    }

    public async Task<Result<AssessmentPasswordStatus>> GetPasswordStatusAsync(long activityId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var assessment = await OwnedAssessment(db, activityId).AsNoTracking().SingleOrDefaultAsync(ct);
        return assessment is null
            ? Result.Failure<AssessmentPasswordStatus>(AssessmentErrors.NotFound)
            : Result.Success(new AssessmentPasswordStatus(AssessmentPassword.IsConfigured(assessment)));
    }

    public async Task<Result<AssessmentPasswordStatus>> SetPasswordAsync(long activityId, string password, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var owned = OwnedAssessment(db, activityId);
        if (!await owned.AnyAsync(ct))
            return Result.Failure<AssessmentPasswordStatus>(AssessmentErrors.NotFound);

        var hash = AssessmentPassword.Hash(password);
        // Update both columns with the ownership predicate in the write, including if conversion ran concurrently.
        var updated = await owned.ExecuteUpdateAsync(setters => setters
            .SetProperty(a => a.AccessPassword, (string?)null)
            .SetProperty(a => a.AccessPasswordHash, hash)
            .SetProperty(a => a.UpdatedAt, DateTime.UtcNow), ct);
        return updated == 0
            ? Result.Failure<AssessmentPasswordStatus>(AssessmentErrors.NotFound)
            : Result.Success(new AssessmentPasswordStatus(hash is not null));
    }

    private IQueryable<Assessment> OwnedAssessment(AppDbContext db, long activityId)
    {
        var instructorId = _currentUserService.UserId;
        return db.Assessments.Where(a => a.ActivityId == activityId && !a.IsDeleted &&
            a.Activity.Type == ActivityType.Assessment && !a.Activity.IsDeleted &&
            !a.Activity.Module.IsDeleted && !a.Activity.Module.Course.IsDeleted &&
            a.Activity.Module.Course.InstructorId == instructorId);
    }
}
