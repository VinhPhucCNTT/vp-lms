using System.Data;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Api.Services.Content;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assessments;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Assessments;

public interface IAssessmentQuestionManagementService
{
    Task<AssessmentQuestionManagementResponse?> GetAsync(long activityId, CancellationToken ct);
    Task<Result<AssessmentQuestionMutationResponse>> WriteAsync(long activityId, string? revision,
        long? questionId, AssessmentQuestionWriteRequest request, CancellationToken ct);
    Task<Result<AssessmentQuestionMutationResponse>> RemoveAsync(long activityId, string? revision, long questionId, CancellationToken ct);
    Task<Result<AssessmentQuestionMutationResponse>> ReorderAsync(long activityId, string? revision, long questionId, long neighborId, CancellationToken ct);
}

public sealed class AssessmentQuestionManagementService(
    IDbContextFactory<AppDbContext> dbFactory, CurrentUserService currentUser, SqidsEncoder<long> sqids)
    : IAssessmentQuestionManagementService
{
    private static readonly Error NotFound = new("notfound", "The assessment or question was not found.");
    private static readonly Error Stale = new("assessment_question.stale", "The assessment changed. Check the saved questions before writing again.");
    private static readonly Error OrderExhausted = new("assessment_question.order_exhausted", "No question position is available.");

    public async Task<AssessmentQuestionManagementResponse?> GetAsync(long activityId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var activity = await AssessmentManagementService.OwnedAssessment(db, activityId, currentUser.UserId)
            .AsNoTracking().Include(a => a.Assessment).SingleOrDefaultAsync(ct);
        if (activity?.Assessment is not { } assessment)
            return null;

        var questions = await Questions(db, assessment.Id).AsNoTracking().ToListAsync(ct);
        var groups = await ReadGroupsAsync(db, assessment.Id, ct);
        var reasons = new List<string>();
        if (await HasAttemptsAsync(db, assessment.Id, ct)) reasons.Add("attemptHistory");
        if (activity.IsPublished) reasons.Add("published");
        if (IsGrouped(questions, groups)) reasons.Add("grouped");

        var membership = questions.ToLookup(q => q.GroupId);
        var projectedGroups = groups.Select(group => new ManagedAssessmentQuestionGroup(sqids.Encode(group.Id),
            group.OrderIndex, membership[group.Id].Count(), group.DrawCount, group.PointsPerQuestion, group.IsDeleted)).ToArray();
        var plan = QuestionSelectionService.Validate(assessment.Id, questions, groups);
        var empty = questions.Count == 0 && groups.Count == 0;
        return new AssessmentQuestionManagementResponse(AssessmentManagementService.ToManaged(activity, assessment, sqids),
            questions.Select(ToManaged).ToArray(), projectedGroups, reasons, questions.Count,
            empty ? 0 : plan.Value?.QuestionCount, empty ? 0 : plan.Value?.AvailablePoints, empty ? null : plan.Error?.Code);
    }

    public Task<Result<AssessmentQuestionMutationResponse>> WriteAsync(long activityId, string? revision, long? questionId,
        AssessmentQuestionWriteRequest request, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, id, questions) => ApplyWriteAsync(db, id, questions, questionId, request, ct), ct);

    public Task<Result<AssessmentQuestionMutationResponse>> RemoveAsync(long activityId, string? revision, long questionId, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, _, questions) => RemoveAsync(db, questions, questionId, ct), ct);

    public Task<Result<AssessmentQuestionMutationResponse>> ReorderAsync(long activityId, string? revision, long questionId,
        long neighborId, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, _, questions) => SwapAsync(db, questions, questionId, neighborId, ct), ct);

    private async Task<Result<AssessmentQuestionMutationResponse>> MutateAsync(long activityId, string? revision,
        Func<AppDbContext, long, List<AssessmentQuestion>, Task<Result<AssessmentQuestion>>> apply, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await AssessmentSettingsLock.AcquireAsync(db, activityId, shared: false, ct);
        var target = AssessmentManagementService.OwnedAssessment(db, activityId, currentUser.UserId);
        var activity = await target.AsNoTracking().Include(a => a.Assessment).SingleOrDefaultAsync(ct);
        if (activity?.Assessment is not { } assessment)
            return Result.Failure<AssessmentQuestionMutationResponse>(NotFound);
        if (string.IsNullOrEmpty(revision))
            return Result.Failure<AssessmentQuestionMutationResponse>("assessment_question.revision_required", "Read the assessment before changing questions.");
        if (revision.Length != 16 || !revision.All(Uri.IsHexDigit))
            return Result.Failure<AssessmentQuestionMutationResponse>("assessment_question.invalid_revision", "Supply a valid assessment revision.");
        if (revision != AssessmentManagementService.RevisionOf(activity))
            return Result.Failure<AssessmentQuestionMutationResponse>(Stale);

        if (activity.IsPublished)
            return Result.Failure<AssessmentQuestionMutationResponse>("assessment_question.published", "Published assessment questions are read-only.");
        if (await HasAttemptsAsync(db, assessment.Id, ct))
            return Result.Failure<AssessmentQuestionMutationResponse>("assessment_question.attempt_history", "Question editing is permanently disabled because this assessment has attempt history.");

        var groups = await ReadGroupsAsync(db, assessment.Id, ct);
        var questions = await Questions(db, assessment.Id).ToListAsync(ct);
        if (IsGrouped(questions, groups))
            return Result.Failure<AssessmentQuestionMutationResponse>("assessment_question.grouped", "Grouped assessment questions are read-only.");
        if (AssessmentManagementService.NextRevisionTime(activity.UpdatedAt) is not { } revisedAt)
            return Result.Failure<AssessmentQuestionMutationResponse>("assessment_question.revision_exhausted", "The assessment revision cannot be advanced.");

        var result = await apply(db, assessment.Id, questions);
        if (result.Value is not { } question)
            return Result.Failure<AssessmentQuestionMutationResponse>(result.Error!);

        var advanced = await target.Where(a => a.UpdatedAt == activity.UpdatedAt).ExecuteUpdateAsync(
            setters => setters.SetProperty(a => a.UpdatedAt, revisedAt), ct);
        if (advanced == 0)
            return Result.Failure<AssessmentQuestionMutationResponse>(Stale);
        await tx.CommitAsync(ct);
        return Result.Success(new AssessmentQuestionMutationResponse(AssessmentManagementService.RevisionOf(revisedAt), sqids.Encode(question.Id)));
    }

    private static IQueryable<AssessmentQuestion> Questions(AppDbContext db, long assessmentId) =>
        db.AssessmentQuestions.Where(q => q.AssessmentId == assessmentId).OrderBy(q => q.OrderIndex).ThenBy(q => q.Id);

    private static Task<bool> HasAttemptsAsync(AppDbContext db, long assessmentId, CancellationToken ct) =>
        db.AssessmentAttempts.IgnoreQueryFilters().AnyAsync(attempt => attempt.AssessmentId == assessmentId, ct);

    private static Task<List<AssessmentQuestionGroup>> ReadGroupsAsync(AppDbContext db, long assessmentId, CancellationToken ct) =>
        db.AssessmentQuestionGroups.IgnoreQueryFilters().AsNoTracking().Where(group => group.AssessmentId == assessmentId)
            .OrderBy(group => group.OrderIndex).ThenBy(group => group.Id).ToListAsync(ct);

    private static bool IsGrouped(IReadOnlyList<AssessmentQuestion> questions, IReadOnlyList<AssessmentQuestionGroup> groups) =>
        groups.Count > 0 || questions.Any(question => question.GroupId is not null);

    private ManagedAssessmentQuestion ToManaged(AssessmentQuestion question)
    {
        var content = AssessmentQuestionAuthoring.OwnerContent(question);
        return new ManagedAssessmentQuestion(sqids.Encode(question.Id), question.QuestionType.ToString(), question.Text,
            question.Points, question.OrderIndex, question.GroupId is { } group ? sqids.Encode(group) : null,
            question.QuestionId is not null, content, content is null ? "assessment_question.unsupported_content" : null);
    }

    private static async Task<Result<AssessmentQuestion>> ApplyWriteAsync(AppDbContext db, long assessmentId,
        List<AssessmentQuestion> questions, long? questionId, AssessmentQuestionWriteRequest request, CancellationToken ct)
    {
        var question = questionId is { } id ? questions.Find(row => row.Id == id) : null;
        if (questionId is not null && question is null)
            return Result.Failure<AssessmentQuestion>(NotFound);
        if (question is null && questions.Count >= AssessmentQuestionAuthoring.MaxQuestions)
            return Result.Failure<AssessmentQuestion>("assessment_question.question_limit", "An assessment can contain at most 100 live questions.");
        if (question is null && questions.LastOrDefault()?.OrderIndex == int.MaxValue)
            return Result.Failure<AssessmentQuestion>(OrderExhausted);

        var validated = AssessmentQuestionAuthoring.Validate(request, question);
        if (validated.Value is not { } authored)
            return Result.Failure<AssessmentQuestion>(validated.Error!);

        using var content = authored.Content;
        if (question is null)
        {
            question = new AssessmentQuestion
            {
                AssessmentId = assessmentId,
                OrderIndex = (questions.LastOrDefault()?.OrderIndex ?? -1) + 1,
                QuestionData = content
            };
            questions.Add(question);
            db.AssessmentQuestions.Add(question);
        }

        question.Text = authored.Prompt;
        question.Points = authored.Points;
        question.QuestionType = authored.Type;
        question.QuestionData = content;
        var plan = QuestionSelectionService.Validate(assessmentId, questions, []);
        if (!plan.IsSuccess)
            return Result.Failure<AssessmentQuestion>(plan.Error!);
        await db.SaveChangesAsync(ct);
        return Result.Success(question);
    }

    private static async Task<Result<AssessmentQuestion>> RemoveAsync(AppDbContext db,
        List<AssessmentQuestion> questions, long questionId, CancellationToken ct)
    {
        if (questions.Find(question => question.Id == questionId) is not { } row)
            return Result.Failure<AssessmentQuestion>(NotFound);
        row.IsDeleted = true;
        row.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Result.Success(row);
    }

    private static async Task<Result<AssessmentQuestion>> SwapAsync(AppDbContext db, List<AssessmentQuestion> questions,
        long questionId, long neighborId, CancellationToken ct)
    {
        var index = questions.FindIndex(row => row.Id == questionId);
        var neighborIndex = questions.FindIndex(row => row.Id == neighborId);
        if (index < 0 || neighborIndex < 0)
            return Result.Failure<AssessmentQuestion>(NotFound);
        if (Math.Abs(index - neighborIndex) != 1)
            return Result.Failure<AssessmentQuestion>("assessment_question.invalid_order", "Choose two distinct adjacent questions.");

        long temporary = int.MinValue;
        foreach (var row in questions)
        {
            if (row.OrderIndex > temporary) break;
            temporary++;
        }
        if (temporary > int.MaxValue)
            return Result.Failure<AssessmentQuestion>(OrderExhausted);

        var question = questions[index];
        var neighbor = questions[neighborIndex];
        var original = question.OrderIndex;
        var final = neighbor.OrderIndex;
        question.OrderIndex = (int)temporary;
        await db.SaveChangesAsync(ct);
        neighbor.OrderIndex = original;
        await db.SaveChangesAsync(ct);
        question.OrderIndex = final;
        await db.SaveChangesAsync(ct);
        return Result.Success(question);
    }
}
