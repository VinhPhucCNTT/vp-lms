using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Services.Assessments;

public sealed partial class AssessmentQuestionManagementService
{
    private static readonly Error GroupOrderExhausted = new("assessment_question.order_exhausted", "No group position is available.");

    public Task<Result<AssessmentGroupMutationResponse>> WriteGroupAsync(long activityId, string? revision, long? groupId,
        AssessmentGroupWriteRequest request, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, assessmentId, _, groups) =>
            WriteGroupAsync(db, assessmentId, groups, groupId, request, ct),
            (group, updated) => new AssessmentGroupMutationResponse(updated, sqids.Encode(group.Id)), ct);

    public Task<Result<AssessmentGroupMutationResponse>> RemoveGroupAsync(long activityId, string? revision, long groupId,
        CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, _, questions, groups) =>
            RemoveGroupAsync(db, questions, groups, groupId, ct),
            (group, updated) => new AssessmentGroupMutationResponse(updated, sqids.Encode(group.Id)), ct);

    public Task<Result<AssessmentGroupMutationResponse>> ReorderGroupsAsync(long activityId, string? revision, long groupId,
        long neighborId, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, _, _, groups) =>
            SwapAsync(db, groups, groupId, neighborId, row => row.Id, row => row.OrderIndex,
                (row, order) => row.OrderIndex = order, GroupOrderExhausted, ct),
            (group, updated) => new AssessmentGroupMutationResponse(updated, sqids.Encode(group.Id)), ct);

    public Task<Result<AssessmentGroupMutationResponse>> SetMembershipAsync(long activityId, string? revision, long? groupId,
        long[] questionIds, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, _, questions, groups) =>
            SetMembershipAsync(db, questions, groups, groupId, questionIds, ct),
            (_, updated) => new AssessmentGroupMutationResponse(updated, groupId is { } id ? sqids.Encode(id) : null), ct);

    public Task<Result<AssessmentGroupMutationResponse>> UngroupAsync(long activityId, string? revision, CancellationToken ct) =>
        MutateAsync(activityId, revision, (db, _, questions, groups) => UngroupAsync(db, questions, groups, ct),
            (_, updated) => new AssessmentGroupMutationResponse(updated, null), ct);

    private static async Task<Result<AssessmentQuestionGroup>> WriteGroupAsync(AppDbContext db, long assessmentId,
        List<AssessmentQuestionGroup> groups, long? groupId, AssessmentGroupWriteRequest request, CancellationToken ct)
    {
        var group = groupId is { } id ? groups.Find(row => row.Id == id) : null;
        if (groupId is not null && group is null)
            return Result.Failure<AssessmentQuestionGroup>(NotFound);
        if (request.DrawCount is not (>= 1 and <= AssessmentQuestionAuthoring.MaxQuestions) ||
            AssessmentQuestionAuthoring.ReadPoints(request.PointsPerQuestion) is not { } points)
            return Result.Failure<AssessmentQuestionGroup>("assessment_group.invalid_configuration",
                "Enter a draw count from 1 to 100 and points from 0.01 to 999.99 with up to two decimal places.");

        if (group is null)
        {
            if (groups.Count >= AssessmentQuestionAuthoring.MaxQuestions)
                return Result.Failure<AssessmentQuestionGroup>("assessment_group.group_limit", "An assessment can contain at most 100 live groups.");
            var lastOrder = groups.LastOrDefault()?.OrderIndex ?? -1;
            if (lastOrder == int.MaxValue)
                return Result.Failure<AssessmentQuestionGroup>(GroupOrderExhausted);
            group = new AssessmentQuestionGroup { AssessmentId = assessmentId, OrderIndex = lastOrder + 1 };
            db.AssessmentQuestionGroups.Add(group);
        }

        group.DrawCount = request.DrawCount.Value;
        group.PointsPerQuestion = points;
        await db.SaveChangesAsync(ct);
        return Result.Success(group);
    }

    private static async Task<Result<AssessmentQuestionGroup>> RemoveGroupAsync(AppDbContext db,
        List<AssessmentQuestion> questions, List<AssessmentQuestionGroup> groups, long groupId, CancellationToken ct)
    {
        if (groups.Find(row => row.Id == groupId) is not { } group)
            return Result.Failure<AssessmentQuestionGroup>(NotFound);
        if (groups.Count == 1)
            return Result.Failure<AssessmentQuestionGroup>("assessment_group.last_group", "Use ungrouped questions to remove the final group.");

        foreach (var question in questions.Where(row => row.GroupId == groupId))
            question.GroupId = null;
        group.IsDeleted = true;
        group.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Result.Success(group);
    }

    private static async Task<Result<bool>> SetMembershipAsync(AppDbContext db, List<AssessmentQuestion> questions,
        List<AssessmentQuestionGroup> groups, long? groupId, long[] questionIds, CancellationToken ct)
    {
        if (groupId is { } id && !groups.Any(group => group.Id == id))
            return Result.Failure<bool>(NotFound);
        var members = questions.Where(question => questionIds.Contains(question.Id)).ToArray();
        if (members.Length != questionIds.Length)
            return Result.Failure<bool>(NotFound);
        if (groups.Count == 0)
            return Result.Failure<bool>("assessment_group.no_groups", "Create a group before changing memberships.");

        foreach (var member in members)
            member.GroupId = groupId;
        await db.SaveChangesAsync(ct);
        return Result.Success(true);
    }

    private static async Task<Result<bool>> UngroupAsync(AppDbContext db, List<AssessmentQuestion> questions,
        List<AssessmentQuestionGroup> groups, CancellationToken ct)
    {
        if (!QuestionSelectionService.UsesGroups(questions, groups))
            return Result.Failure<bool>("assessment_group.no_groups", "The assessment already uses ungrouped questions.");
        foreach (var question in questions)
            question.GroupId = null;
        var now = DateTime.UtcNow;
        foreach (var group in groups)
        {
            group.IsDeleted = true;
            group.DeletedAt = now;
        }
        await db.SaveChangesAsync(ct);
        return Result.Success(true);
    }
}
