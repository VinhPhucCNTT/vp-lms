using Backend.Api.Core.Common;
using Backend.Api.Services.Assessments.Graders;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Services.Assessments;

public interface IAssessmentGradingService
{
    Result Grade(AssessmentAttempt attempt, DateTime now);
}

public sealed class AssessmentGradingService(IEnumerable<IQuestionGrader> graders) : IAssessmentGradingService
{
    public Result Grade(AssessmentAttempt attempt, DateTime now)
    {
        decimal total = 0;
        foreach (var question in attempt.Questions)
        {
            var grader = graders.FirstOrDefault(g => g.Type == question.AssessmentQuestion.QuestionType);
            if (grader is null)
                return Result.Failure(new Error("grading.unsupported_type", "This question cannot be graded."));

            var result = grader.Grade(question.AssessmentQuestion, question.Answer);
            if (!result.IsSuccess)
                return Result.Failure(result.Error!);

            // Single choice awards the points captured for the attempt, even if the source value changed.
            var earned = result.Value!.IsCorrect == true ? question.Points : 0;
            if (question.Answer is { } answer)
            {
                answer.EarnedPoints = earned;
                answer.IsCorrect = result.Value.IsCorrect;
                answer.GradedAt = now;
            }
            total += earned;
        }

        attempt.TotalScore = total;
        return Result.Success();
    }
}
