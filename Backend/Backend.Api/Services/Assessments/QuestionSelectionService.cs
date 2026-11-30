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
}

public sealed class QuestionSelectionService : IQuestionSelectionService
{
    public async Task<Result<IReadOnlyList<SelectedQuestion>>> SelectForAttemptAsync(
        AppDbContext db, long assessmentId, CancellationToken ct)
    {
        var questions = await db.AssessmentQuestions.AsNoTracking()
            .Where(q => q.AssessmentId == assessmentId)
            .OrderBy(q => q.OrderIndex)
            .ToListAsync(ct);
        if (questions.Count == 0)
            return Result.Failure<IReadOnlyList<SelectedQuestion>>("assessment.no_questions", "This assessment has no questions.");
        if (questions.Any(q => q.QuestionType != QuestionType.MultipleChoice ||
            SingleChoiceContract.ReadQuestion(q.QuestionData) is null || q.Points <= 0))
            return Result.Failure<IReadOnlyList<SelectedQuestion>>("assessment.unsupported_questions",
                "This assessment is unavailable. It must contain only valid single-choice questions.");
        // AssessmentAttempt.TotalScore is stored as numeric(5,2).
        if (questions.Sum(q => q.Points) > 999.99m)
            return Result.Failure<IReadOnlyList<SelectedQuestion>>("assessment.unsupported_points",
                "This assessment exceeds the supported point total.");

        return Result.Success<IReadOnlyList<SelectedQuestion>>(
            questions.Select(q => new SelectedQuestion(q.Id, q.OrderIndex, q.Points)).ToList());
    }
}
