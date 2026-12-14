using System.Data;
using System.Text.Json;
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
    Task<Result<AssessmentQuestionCopyResponse>> CopyAsync(long activityId, string? revision, long bankId,
        long[] questionIds, JsonElement points, long? groupId, CancellationToken ct);
    Task<Result<AssessmentGroupMutationResponse>> WriteGroupAsync(long activityId, string? revision, long? groupId,
        AssessmentGroupWriteRequest request, CancellationToken ct);
    Task<Result<AssessmentGroupMutationResponse>> RemoveGroupAsync(long activityId, string? revision, long groupId, CancellationToken ct);
    Task<Result<AssessmentGroupMutationResponse>> ReorderGroupsAsync(long activityId, string? revision, long groupId,
        long neighborId, CancellationToken ct);
    Task<Result<AssessmentGroupMutationResponse>> SetMembershipAsync(long activityId, string? revision, long? groupId,
        long[] questionIds, CancellationToken ct);
    Task<Result<AssessmentGroupMutationResponse>> UngroupAsync(long activityId, string? revision, CancellationToken ct);
}

public sealed partial class AssessmentQuestionManagementService(
    IDbContextFactory<AppDbContext> dbFactory, CurrentUserService currentUser, SqidsEncoder<long> sqids)
    : IAssessmentQuestionManagementService
{
    internal const int MaxCopyQuestions = 20;
    private static readonly Error NotFound = new("notfound", "The assessment or question was not found.");
    private static readonly Error Stale = new("assessment_question.stale", "The assessment changed. Check the saved questions before writing again.");
    private static readonly Error OrderExhausted = new("assessment_question.order_exhausted", "No question position is available.");
    private static readonly Error QuestionLimit = new("assessment_question.question_limit", "An assessment can contain at most 100 live questions.");

    public async Task<AssessmentQuestionManagementResponse?> GetAsync(long activityId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var activity = await AssessmentManagementService.OwnedAssessment(db, activityId, currentUser.UserId)
            .AsNoTracking().Include(a => a.Assessment).SingleOrDefaultAsync(ct);
        if (activity?.Assessment is not { } assessment)
            return null;

        var questions = await QuestionSelectionService.LiveQuestions(db, assessment.Id).AsNoTracking().ToListAsync(ct);
        var groups = await QuestionSelectionService.ReadGroupsAsync(db, assessment.Id, ct);
        var reasons = new List<string>();
        if (await HasAttemptsAsync(db, assessment.Id, ct)) reasons.Add("attemptHistory");
        if (activity.IsPublished) reasons.Add("published");
        var grouped = QuestionSelectionService.UsesGroups(questions, groups);

        var membership = questions.ToLookup(q => q.GroupId);
        var projectedGroups = groups.Select(group => new ManagedAssessmentQuestionGroup(sqids.Encode(group.Id),
            group.OrderIndex, membership[group.Id].Count(), group.DrawCount, group.PointsPerQuestion, group.IsDeleted)).ToArray();
        var plan = QuestionSelectionService.Validate(assessment.Id, questions, groups);
        var empty = questions.Count == 0 && !grouped;
        return new AssessmentQuestionManagementResponse(AssessmentManagementService.ToManaged(activity, assessment, sqids),
            questions.Select(ToManaged).ToArray(), projectedGroups, reasons, questions.Count,
            empty ? 0 : plan.Value?.QuestionCount, empty ? 0 : plan.Value?.AvailablePoints, empty ? null : plan.Error?.Code,
            AssessmentPublication.Validate(assessment, questions, plan, DateTime.UtcNow), grouped);
    }

    public Task<Result<AssessmentQuestionMutationResponse>> WriteAsync(long activityId, string? revision, long? questionId,
        AssessmentQuestionWriteRequest request, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, id, questions, groups) =>
            ApplyWriteAsync(db, id, questions, groups, questionId, request, ct), QuestionReceipt, ct);

    public Task<Result<AssessmentQuestionMutationResponse>> RemoveAsync(long activityId, string? revision, long questionId, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, _, questions, _) =>
            RemoveAsync(db, questions, questionId, ct), QuestionReceipt, ct);

    public Task<Result<AssessmentQuestionMutationResponse>> ReorderAsync(long activityId, string? revision, long questionId,
        long neighborId, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, _, questions, _) =>
            SwapAsync(db, questions, questionId, neighborId, row => row.Id, row => row.OrderIndex,
                (row, order) => row.OrderIndex = order, OrderExhausted, ct), QuestionReceipt, ct);

    public Task<Result<AssessmentQuestionCopyResponse>> CopyAsync(long activityId, string? revision, long bankId,
        long[] questionIds, JsonElement points, long? groupId, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, id, questions, groups) =>
            CopyAsync(db, id, questions, groups, bankId, questionIds, points, groupId, ct),
            (copies, savedRevision) => new AssessmentQuestionCopyResponse(savedRevision,
                copies.Select(copy => sqids.Encode(copy.Id)).ToArray()), ct);

    private AssessmentQuestionMutationResponse QuestionReceipt(AssessmentQuestion question, string revision) =>
        new(revision, sqids.Encode(question.Id));

    private async Task<Result<TResponse>> MutateAsync<T, TResponse>(long activityId, string? revision,
        Func<AppDbContext, long, List<AssessmentQuestion>, List<AssessmentQuestionGroup>, Task<Result<T>>> apply,
        Func<T, string, TResponse> receipt, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await AssessmentSettingsLock.AcquireAsync(db, activityId, shared: false, ct);
        var target = AssessmentManagementService.OwnedAssessment(db, activityId, currentUser.UserId);
        var activity = await target.AsNoTracking().Include(a => a.Assessment).SingleOrDefaultAsync(ct);
        if (activity?.Assessment is not { } assessment)
            return Result.Failure<TResponse>(NotFound);
        if (string.IsNullOrEmpty(revision))
            return Result.Failure<TResponse>("assessment_question.revision_required", "Read the assessment before changing questions.");
        if (revision.Length != 16 || !revision.All(Uri.IsHexDigit))
            return Result.Failure<TResponse>("assessment_question.invalid_revision", "Supply a valid assessment revision.");
        if (revision != AssessmentManagementService.RevisionOf(activity))
            return Result.Failure<TResponse>(Stale);

        if (activity.IsPublished)
            return Result.Failure<TResponse>("assessment_question.published", "Published assessment questions are read-only.");
        if (await HasAttemptsAsync(db, assessment.Id, ct))
            return Result.Failure<TResponse>("assessment_question.attempt_history", "Question editing is permanently disabled because this assessment has attempt history.");

        var groups = await db.AssessmentQuestionGroups.Where(group => group.AssessmentId == assessment.Id)
            .OrderBy(group => group.OrderIndex).ToListAsync(ct);
        var questions = await QuestionSelectionService.LiveQuestions(db, assessment.Id).ToListAsync(ct);
        if (AssessmentManagementService.NextRevisionTime(activity.UpdatedAt) is not { } revisedAt)
            return Result.Failure<TResponse>("assessment_question.revision_exhausted", "The assessment revision cannot be advanced.");

        var result = await apply(db, assessment.Id, questions, groups);
        if (!result.IsSuccess)
            return Result.Failure<TResponse>(result.Error!);

        var advanced = await target.Where(a => a.UpdatedAt == activity.UpdatedAt).ExecuteUpdateAsync(
            setters => setters.SetProperty(a => a.UpdatedAt, revisedAt), ct);
        if (advanced == 0)
            return Result.Failure<TResponse>(Stale);
        await tx.CommitAsync(ct);
        return Result.Success(receipt(result.Value!, AssessmentManagementService.RevisionOf(revisedAt)));
    }

    private async Task<Result<List<AssessmentQuestion>>> CopyAsync(AppDbContext db, long assessmentId,
        List<AssessmentQuestion> questions, List<AssessmentQuestionGroup> groups,
        long bankId, long[] ids, JsonElement inputPoints, long? groupId, CancellationToken ct)
    {
        if (!await QuestionBankService.LockOwnedBankAsync(db, bankId, currentUser.UserId, ct))
            return Result.Failure<List<AssessmentQuestion>>(NotFound);
        var sources = await db.Questions.AsNoTracking()
            .Where(question => question.QuestionBankId == bankId && ids.Contains(question.Id))
            .ToDictionaryAsync(question => question.Id, ct);
        var copies = new List<AssessmentQuestion>(ids.Length);
        try
        {
            if (sources.Count != ids.Length)
                return Result.Failure<List<AssessmentQuestion>>(NotFound);
            if (groupId is { } group && !groups.Any(row => row.Id == group))
                return Result.Failure<List<AssessmentQuestion>>(NotFound);
            if (groupId is null && QuestionSelectionService.UsesGroups(questions, groups))
                return Result.Failure<List<AssessmentQuestion>>("assessment_question.group_required", "Choose a live destination group.");
            if (AssessmentQuestionAuthoring.ReadPoints(inputPoints) is not { } points)
                return Result.Failure<List<AssessmentQuestion>>("assessment_question.invalid_points", "Enter points from 0.01 to 999.99 with up to two decimal places.");
            if (questions.Count + ids.Length > AssessmentQuestionAuthoring.MaxQuestions)
                return Result.Failure<List<AssessmentQuestion>>(QuestionLimit);
            if (questions.Any(question => question.QuestionId is { } source && sources.ContainsKey(source)))
                return Result.Failure<List<AssessmentQuestion>>("assessment_question.already_copied", "The assessment already has a live copy of a selected question.");

            var order = questions.LastOrDefault()?.OrderIndex ?? -1;
            if ((long)order + ids.Length > int.MaxValue)
                return Result.Failure<List<AssessmentQuestion>>(OrderExhausted);
            if (groupId is null && questions.Sum(question => question.Points) + points * ids.Length > QuestionSelectionService.MaxAvailablePoints)
                return Result.Failure<List<AssessmentQuestion>>("assessment.unsupported_points", "This assessment exceeds the supported point total.");

            foreach (var id in ids)
            {
                var copy = AssessmentQuestionAuthoring.CopySnapshot(sources[id], assessmentId, groupId, points, ++order);
                if (copy is null)
                    return Result.Failure<List<AssessmentQuestion>>("assessment_question.invalid_source_content", "A selected bank question has unsupported content.");
                copies.Add(copy);
            }
            db.AssessmentQuestions.AddRange(copies);
            await db.SaveChangesAsync(ct);
            return Result.Success(copies);
        }
        finally
        {
            foreach (var source in sources.Values)
                source.QuestionData.Dispose();
            foreach (var copy in copies)
                copy.QuestionData.Dispose();
        }
    }

    private static Task<bool> HasAttemptsAsync(AppDbContext db, long assessmentId, CancellationToken ct) =>
        db.AssessmentAttempts.IgnoreQueryFilters().AnyAsync(attempt => attempt.AssessmentId == assessmentId, ct);

    private ManagedAssessmentQuestion ToManaged(AssessmentQuestion question)
    {
        var content = AssessmentQuestionAuthoring.OwnerContent(question);
        return new ManagedAssessmentQuestion(sqids.Encode(question.Id), question.QuestionType.ToString(), question.Text,
            question.Points, question.OrderIndex, question.GroupId is { } group ? sqids.Encode(group) : null,
            question.QuestionId is not null, content, content is null ? "assessment_question.unsupported_content" : null);
    }

    private async Task<Result<AssessmentQuestion>> ApplyWriteAsync(AppDbContext db, long assessmentId,
        List<AssessmentQuestion> questions, List<AssessmentQuestionGroup> groups, long? questionId,
        AssessmentQuestionWriteRequest request, CancellationToken ct)
    {
        var question = questionId is { } id ? questions.Find(row => row.Id == id) : null;
        if (questionId is not null && question is null)
            return Result.Failure<AssessmentQuestion>(NotFound);
        if (question is null && questions.Count >= AssessmentQuestionAuthoring.MaxQuestions)
            return Result.Failure<AssessmentQuestion>(QuestionLimit);
        if (question is null && questions.LastOrDefault()?.OrderIndex == int.MaxValue)
            return Result.Failure<AssessmentQuestion>(OrderExhausted);
        var group = request.GroupId is { } idText && sqids.Decode(idText) is [> 0 and var decoded]
            ? groups.Find(row => row.Id == decoded)
            : null;
        if (request.GroupId is not null && questionId is not null)
            return Result.Failure<AssessmentQuestion>("assessment_question.use_membership", "Change question membership separately.");
        if (request.GroupId is not null && group is null)
            return Result.Failure<AssessmentQuestion>(NotFound);

        var ungrouped = !QuestionSelectionService.UsesGroups(questions, groups);
        // An ungrouped draft may inherit several invalid local scores or an excessive total.
        // Permit point repairs one row at a time when every grading contract can already participate.
        var repairingPoints = question is not null && ungrouped &&
            !QuestionSelectionService.Validate(assessmentId, questions, []).IsSuccess &&
            questions.All(row => ParticipationQuestion.Read(row.QuestionType, row.QuestionData) is not null);

        var validated = AssessmentQuestionAuthoring.Validate(request, question);
        if (validated.Value is not { } authored)
            return Result.Failure<AssessmentQuestion>(validated.Error!);

        using var content = authored.Content;
        if (question is null)
        {
            question = new AssessmentQuestion
            {
                AssessmentId = assessmentId,
                GroupId = group?.Id,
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
        if (ungrouped && !repairingPoints)
        {
            var plan = QuestionSelectionService.Validate(assessmentId, questions, []);
            if (!plan.IsSuccess)
                return Result.Failure<AssessmentQuestion>(plan.Error!);
        }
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

    private static async Task<Result<T>> SwapAsync<T>(AppDbContext db, List<T> rows,
        long rowId, long neighborId, Func<T, long> id, Func<T, int> order, Action<T, int> setOrder,
        Error exhausted, CancellationToken ct)
    {
        var index = rows.FindIndex(row => id(row) == rowId);
        var neighborIndex = rows.FindIndex(row => id(row) == neighborId);
        if (index < 0 || neighborIndex < 0)
            return Result.Failure<T>(NotFound);
        if (Math.Abs(index - neighborIndex) != 1)
            return Result.Failure<T>("assessment_question.invalid_order", "Choose two distinct adjacent positions.");

        long temporary = int.MinValue;
        foreach (var row in rows)
        {
            if (order(row) > temporary) break;
            temporary++;
        }
        if (temporary > int.MaxValue)
            return Result.Failure<T>(exhausted);

        var rowToMove = rows[index];
        var neighbor = rows[neighborIndex];
        var original = order(rowToMove);
        var final = order(neighbor);
        setOrder(rowToMove, (int)temporary);
        await db.SaveChangesAsync(ct);
        setOrder(neighbor, original);
        await db.SaveChangesAsync(ct);
        setOrder(rowToMove, final);
        await db.SaveChangesAsync(ct);
        return Result.Success(rowToMove);
    }
}
