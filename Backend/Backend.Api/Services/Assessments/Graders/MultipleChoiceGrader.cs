using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Services.Assessments.Graders;

public sealed class MultipleChoiceGrader : IQuestionGrader
{
    public QuestionType Type => QuestionType.MultipleChoice;

    public Result<GradeResult> Grade(AssessmentQuestion question, AttemptAnswer? answer)
    {
        var content = SingleChoiceContract.ReadQuestion(question.QuestionData);
        if (content is null)
            return Result<GradeResult>.Failure(QuestionErrors.InvalidContent);
        if (answer is null)
            return Result.Success(new GradeResult(0, false));

        var optionId = SingleChoiceContract.ReadAnswer(answer.AnswerData, content);
        if (optionId is null)
            return Result.Failure<GradeResult>("answer.invalid", "Invalid multiple-choice answer.");

        var correct = content.Options.Single(o => o.IsCorrect).Id == optionId;
        return Result.Success(new GradeResult(correct ? question.Points : 0, correct));
    }
}
