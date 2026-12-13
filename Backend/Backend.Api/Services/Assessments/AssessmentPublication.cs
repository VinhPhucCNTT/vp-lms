using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Content;

namespace Backend.Api.Services.Assessments;

internal static class AssessmentPublication
{
    internal static Error? Validate(Assessment assessment, IReadOnlyList<AssessmentQuestion> questions,
        Result<QuestionSelectionPlan> plan, DateTime now)
    {
        if (!plan.IsSuccess)
            return plan.Error;
        if (assessment.MaxAttempts < 1)
            return new("assessment.invalid_publication_attempts", "Set a positive maximum number of attempts before publishing.");
        if (assessment.AvailableUntil <= assessment.AvailableFrom)
            return new("assessment.invalid_publication_dates", "Set a closing time after the opening time before publishing.");
        if (!ValidTiming(assessment.TimeLimitMinutes, assessment.AvailableFrom, now))
            return new("assessment.invalid_publication_timing", "Set a time limit that the student attempt can support before publishing.");

        var position = 0;
        foreach (var question in questions.Where(q => !q.IsDeleted).OrderBy(q => q.OrderIndex))
        {
            position++;
            if (string.IsNullOrWhiteSpace(question.Text))
                return new("assessment.invalid_publication_prompt", $"Question {position} needs a prompt.");
            if (question.QuestionType == QuestionType.ShortAnswer &&
                ParticipationQuestion.Read(question.QuestionType, question.QuestionData)?.ShortAnswer is { } text &&
                text.AcceptedAnswers.Any(answer => answer.Trim().AsSpan().IndexOfAny('\r', '\n') >= 0))
                return new("assessment.invalid_publication_short_answer",
                    $"Question {position} has an accepted answer that cannot be entered on a single line.");
        }
        return null;
    }

    private static bool ValidTiming(double minutes, DateTime? opens, DateTime now)
    {
        // Student overview rounds positive durations up to an Int32. Start uses the actual value.
        if (!double.IsFinite(minutes) || Math.Ceiling(minutes) > int.MaxValue)
            return false;
        if (minutes <= 0)
            return true;

        var earliestStart = opens is { } opening && opening > now ? opening : now;
        try
        {
            return (earliestStart.AddMinutes(minutes) - earliestStart).Ticks >= TimeSpan.TicksPerMicrosecond;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
