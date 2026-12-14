using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assessments;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Services.Assessments;

public interface IQuestionSelectionService
{
    Task<Result<IReadOnlyList<SelectedQuestion>>> SelectForAttemptAsync(
        AppDbContext db, long assessmentId, CancellationToken ct);
    Task<Result<QuestionSelectionPlan>> GetPlanAsync(AppDbContext db, long assessmentId, CancellationToken ct);
}

public sealed record QuestionPool(IReadOnlyList<SelectedQuestion> Candidates, int DrawCount, decimal PointsPerQuestion);

public sealed record QuestionSelectionPlan(IReadOnlyList<SelectedQuestion> Ungrouped, IReadOnlyList<QuestionPool> Pools)
{
    public int QuestionCount => Ungrouped.Count + Pools.Sum(p => p.DrawCount);
    public decimal AvailablePoints => Ungrouped.Sum(q => q.Points) + Pools.Sum(p => p.DrawCount * p.PointsPerQuestion);

    public IReadOnlyList<SelectedQuestion> Draw(Random random)
    {
        if (Pools.Count == 0)
            return Ungrouped;

        var result = new List<SelectedQuestion>(QuestionCount);
        foreach (var pool in Pools)
        {
            var candidates = pool.Candidates.ToArray();
            // Partial Fisher–Yates gives both an unbiased subset and an unbiased order.
            for (var index = 0; index < pool.DrawCount; index++)
            {
                var next = random.Next(index, candidates.Length);
                (candidates[index], candidates[next]) = (candidates[next], candidates[index]);
                result.Add(candidates[index] with { OrderIndex = result.Count });
            }
        }
        return result;
    }
}

public sealed class QuestionSelectionService : IQuestionSelectionService
{
    internal const decimal MaxAvailablePoints = 999.99m;
    public async Task<Result<IReadOnlyList<SelectedQuestion>>> SelectForAttemptAsync(
        AppDbContext db, long assessmentId, CancellationToken ct)
    {
        var plan = await GetPlanAsync(db, assessmentId, ct);
        return plan.IsSuccess
            ? Result.Success(plan.Value!.Draw(Random.Shared))
            : Result.Failure<IReadOnlyList<SelectedQuestion>>(plan.Error!);
    }

    public async Task<Result<QuestionSelectionPlan>> GetPlanAsync(AppDbContext db, long assessmentId, CancellationToken ct)
    {
        var questions = await LiveQuestions(db, assessmentId).AsNoTracking().ToListAsync(ct);
        var groups = await ReadGroupsAsync(db, assessmentId, ct);
        return Validate(assessmentId, questions, groups);
    }

    internal static IQueryable<AssessmentQuestion> LiveQuestions(AppDbContext db, long assessmentId) =>
        db.AssessmentQuestions.Where(q => q.AssessmentId == assessmentId).OrderBy(q => q.OrderIndex).ThenBy(q => q.Id);

    internal static Task<List<AssessmentQuestionGroup>> ReadGroupsAsync(AppDbContext db, long assessmentId, CancellationToken ct) =>
        db.AssessmentQuestionGroups.IgnoreQueryFilters().AsNoTracking().Where(group => group.AssessmentId == assessmentId)
            .OrderBy(group => group.OrderIndex).ThenBy(group => group.Id).ToListAsync(ct);

    internal static bool UsesGroups(IEnumerable<AssessmentQuestion> questions, IEnumerable<AssessmentQuestionGroup> groups) =>
        groups.Any(group => !group.IsDeleted) || questions.Any(question => !question.IsDeleted && question.GroupId is not null);

    public static Result<QuestionSelectionPlan> Validate(long assessmentId, IReadOnlyList<AssessmentQuestion> sourceQuestions,
        IReadOnlyList<AssessmentQuestionGroup> sourceGroups)
    {
        var questions = sourceQuestions.Where(q => !q.IsDeleted).OrderBy(q => q.OrderIndex).ToList();
        if (questions.Count == 0)
            return Result.Failure<QuestionSelectionPlan>("assessment.no_questions", "This assessment has no questions.");
        if (questions.Select(q => q.Id).Distinct().Count() != questions.Count || questions.Any(q =>
            q.AssessmentId != assessmentId || ParticipationQuestion.Read(q.QuestionType, q.QuestionData) is null))
            return Result.Failure<QuestionSelectionPlan>("assessment.unsupported_questions",
                "This assessment is unavailable. It contains an unsupported or invalid question.");

        if (!UsesGroups(questions, sourceGroups))
        {
            if (questions.Any(q => !ValidPoints(q.Points)) ||
                questions.Select(q => q.OrderIndex).Distinct().Count() != questions.Count)
                return Result.Failure<QuestionSelectionPlan>("assessment.unsupported_questions",
                    "This assessment has invalid question points or ordering.");
            return CheckTotal(new QuestionSelectionPlan(
                questions.Select(q => new SelectedQuestion(q.Id, q.OrderIndex, q.Points)).ToList(), []));
        }

        var groups = sourceGroups.Where(g => !g.IsDeleted).OrderBy(g => g.OrderIndex).ToList();
        var ids = groups.Select(g => g.Id).ToHashSet();
        if (groups.Count == 0 || ids.Count != groups.Count ||
            groups.Select(g => g.OrderIndex).Distinct().Count() != groups.Count ||
            groups.Any(g => g.AssessmentId != assessmentId || g.DrawCount <= 0 || !ValidPoints(g.PointsPerQuestion)) ||
            questions.Any(q => q.GroupId is not { } id || !ids.Contains(id)))
            return InvalidGroups();

        var members = questions.ToLookup(q => q.GroupId);
        var pools = new List<QuestionPool>();
        foreach (var group in groups)
        {
            var candidates = members[group.Id].Select(q => new SelectedQuestion(q.Id, q.OrderIndex, group.PointsPerQuestion)).ToList();
            if (candidates.Count < group.DrawCount)
                return InvalidGroups();
            pools.Add(new QuestionPool(candidates, group.DrawCount, group.PointsPerQuestion));
        }
        return CheckTotal(new QuestionSelectionPlan([], pools));
    }

    private static bool ValidPoints(decimal points) => points > 0 && points <= 999.99m && decimal.Round(points, 2) == points;

    private static Result<QuestionSelectionPlan> InvalidGroups() => Result.Failure<QuestionSelectionPlan>(
        "assessment.invalid_groups", "This assessment has invalid question groups or too few available questions.");

    private static Result<QuestionSelectionPlan> CheckTotal(QuestionSelectionPlan plan) => plan.AvailablePoints <= MaxAvailablePoints
        ? Result.Success(plan)
        : Result.Failure<QuestionSelectionPlan>("assessment.unsupported_points", "This assessment exceeds the supported point total.");
}
