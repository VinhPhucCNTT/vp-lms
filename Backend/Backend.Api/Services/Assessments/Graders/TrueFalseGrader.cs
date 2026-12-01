using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Services.Assessments.Graders;

public sealed class TrueFalseGrader : IQuestionGrader
{
    public QuestionType Type => QuestionType.TrueFalse;

    public Result<GradeResult> Grade(AssessmentQuestion question, AttemptAnswer? answer)
    {
        var content = ParticipationQuestion.Read(Type, question.QuestionData);
        if (content?.CorrectBoolean is not { } key)
            return Result<GradeResult>.Failure(QuestionErrors.InvalidContent);
        if (answer is null)
            return Result.Success(new GradeResult(0, false));
        if (content.ReadAnswer(answer.AnswerData)?.Value is not { } value)
            return Result.Failure<GradeResult>("answer.invalid", "Invalid true/false answer.");

        var correct = value == key;
        return Result.Success(new GradeResult(correct ? question.Points : 0, correct));
    }
}
