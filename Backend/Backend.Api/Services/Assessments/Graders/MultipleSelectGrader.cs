using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Services.Assessments.Graders;

public sealed class MultipleSelectGrader
    : IQuestionGrader
{
    public QuestionType Type =>
        QuestionType.MultipleSelect;

    public Result<GradeResult> Grade(
        AssessmentQuestion question,
        AttemptAnswer? answer)
    {
        var content =
            ParticipationQuestion.Read(Type, question.QuestionData);

        if (content is null)
        {
            return Result<GradeResult>.Failure(
                QuestionErrors.InvalidContent);
        }

        if (answer is null)
        {
            return Result<GradeResult>.Success(
                new GradeResult(0, false));
        }

        var selected = content.ReadAnswer(answer.AnswerData)?.SelectedOptionIds;

        if (selected is null)
        {
            return Result<GradeResult>.Failure(
                new Error(
                    "answer.invalid",
                    "Invalid multiple-select answer."));
        }

        var correct = content.Options
            .Where(x => x.IsCorrect)
            .Select(x => x.Id)
            .ToHashSet();

        var isCorrect = selected.Count > 0 && correct.SetEquals(selected);

        return Result<GradeResult>.Success(
            new GradeResult(
                isCorrect ? question.Points : 0,
                isCorrect));
    }
}
