using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Services.Assessments.Graders;

public sealed class ShortAnswerGrader
    : IQuestionGrader
{
    public QuestionType Type =>
        QuestionType.ShortAnswer;

    public Result<GradeResult> Grade(
        AssessmentQuestion question,
        AttemptAnswer? answer)
    {
        var contract = ParticipationQuestion.Read(Type, question.QuestionData);
        if (contract?.ShortAnswer is not { } content)
        {
            return Result<GradeResult>.Failure(
                QuestionErrors.InvalidContent);
        }

        if (answer is null)
        {
            return Result<GradeResult>.Success(
                new GradeResult(0, false));
        }

        var text = contract.ReadAnswer(answer.AnswerData)?.Text;

        if (text is null)
        {
            return Result<GradeResult>.Failure(
                new Error(
                    "answer.invalid",
                    "Invalid short-answer response."));
        }

        var submitted = Normalize(
            text,
            content.IsCaseSensitive);

        var correct = submitted.Length > 0 && content.AcceptedAnswers
            .Select(x =>
                Normalize(x, content.IsCaseSensitive))
            .Any(x => x == submitted);

        return Result<GradeResult>.Success(
            new GradeResult(
                correct ? question.Points : 0,
                correct));
    }

    private static string Normalize(
        string value,
        bool caseSensitive)
    {
        value = value.Trim();

        return caseSensitive
            ? value
            : value.ToLowerInvariant();
    }
}
