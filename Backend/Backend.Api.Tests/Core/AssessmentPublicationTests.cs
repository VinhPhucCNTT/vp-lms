using System.Text.Json;
using Backend.Api.Services.Assessments;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Content;

namespace Backend.Api.Tests.Core;

public sealed class AssessmentPublicationTests
{
    private static readonly DateTime Now = new(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("line\rbreak", false)]
    [InlineData("line\nbreak", false)]
    [InlineData("line\r\nbreak", false)]
    [InlineData(" \r\nactual  answer\r\n ", true)]
    public void ChecksEachTrimmedShortAnswerEvenWhenAnotherSynonymIsUsable(string answer, bool compatible)
    {
        using var key = JsonSerializer.SerializeToDocument(new { acceptedAnswers = new[] { "valid", answer } });
        var question = Question(1, QuestionType.ShortAnswer, key);
        var issue = AssessmentPublication.Validate(new Assessment { Id = 1 }, [question],
            QuestionSelectionService.Validate(1, [question], []), Now);
        if (compatible)
            Assert.Null(issue);
        else
        {
            Assert.Equal("assessment.invalid_publication_short_answer", issue?.Code);
            Assert.Contains("Question 1", issue!.Message);
            Assert.DoesNotContain("valid", issue.Message);
            Assert.DoesNotContain(answer, issue.Message);
        }
    }

    [Fact]
    public void CompatibleLegacyLimitsAndOpaqueIdentitiesAreAccepted()
    {
        using var choice = JsonSerializer.SerializeToDocument(new
        {
            options = Enumerable.Range(0, 13).Select(i => new { id = $"legacy option {i}", text = new string('x', 501), isCorrect = i == 1 })
        });
        using var text = JsonSerializer.SerializeToDocument(new { acceptedAnswers = Enumerable.Range(0, 21).Select(i => new string('x', 501) + i) });
        using var boolean = JsonDocument.Parse("""{"correctAnswer":false}""");
        var questions = Enumerable.Range(1, 99).Select(i => Question(i, QuestionType.TrueFalse, boolean)).ToList();
        var longPrompt = Question(100, QuestionType.MultipleChoice, choice);
        longPrompt.Text = new string('p', 4001);
        questions.Add(longPrompt);
        questions.Add(Question(101, QuestionType.ShortAnswer, text));
        var settings = new Assessment { Id = 1, TimeLimitMinutes = 1440.25, MaxAttempts = 150, AvailableUntil = Now.AddDays(-1) };
        Assert.Null(AssessmentPublication.Validate(settings, questions, QuestionSelectionService.Validate(1, questions, []), Now));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-5, true)]
    [InlineData(.25, true)]
    [InlineData(1e-10, false)]
    [InlineData(int.MaxValue, true)]
    [InlineData(2147483647.5, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    [InlineData(double.NegativeInfinity, false)]
    public void ChecksStudentDeadlineAndProjectionWithoutApplyingAuthoringLimit(double minutes, bool compatible)
    {
        using var key = JsonDocument.Parse("""{"correctAnswer":false}""");
        var question = Question(1, QuestionType.TrueFalse, key);
        var assessment = new Assessment { Id = 1, TimeLimitMinutes = minutes };
        var plan = QuestionSelectionService.Validate(1, [question], []);
        var issue = AssessmentPublication.Validate(assessment, [question], plan, Now);
        if (compatible)
            Assert.Null(issue);
        else
            Assert.Equal("assessment.invalid_publication_timing", issue?.Code);
        assessment.TimeLimitMinutes = 30;
        assessment.AvailableFrom = DateTime.MaxValue.AddMinutes(-10);
        Assert.Equal("assessment.invalid_publication_timing",
            AssessmentPublication.Validate(assessment, [question], plan, Now)?.Code);
    }

    [Fact]
    public void ValidatesAllGroupCandidatesButOnlyEffectiveWeightsAndIgnoresDeletedQuestions()
    {
        using var key = JsonDocument.Parse("""{"correctAnswer":false}""");
        var valid = Question(1, QuestionType.TrueFalse, key);
        var blank = Question(2, QuestionType.TrueFalse, key);
        valid.GroupId = blank.GroupId = 5;
        valid.Points = blank.Points = -1;
        blank.Text = " \t";
        var group = new AssessmentQuestionGroup { Id = 5, AssessmentId = 1, DrawCount = 1, PointsPerQuestion = 4 };
        var assessment = new Assessment { Id = 1 };
        AssessmentQuestion[] questions = [valid, blank];
        Assert.Equal("assessment.invalid_publication_prompt",
            AssessmentPublication.Validate(assessment, questions, QuestionSelectionService.Validate(1, questions, [group]), Now)?.Code);
        blank.IsDeleted = true;
        Assert.Null(AssessmentPublication.Validate(assessment, questions, QuestionSelectionService.Validate(1, questions, [group]), Now));
        group.IsDeleted = true;
        Assert.Equal("assessment.invalid_groups",
            AssessmentPublication.Validate(assessment, questions, QuestionSelectionService.Validate(1, questions, [group]), Now)?.Code);
    }

    [Fact]
    public void RequiresAnOrderedWindowAndPositiveAttemptAllowance()
    {
        using var key = JsonDocument.Parse("""{"correctAnswer":false}""");
        var question = Question(1, QuestionType.TrueFalse, key);
        var plan = QuestionSelectionService.Validate(1, [question], []);
        var assessment = new Assessment { Id = 1, MaxAttempts = 0 };
        Assert.Equal("assessment.invalid_publication_attempts", AssessmentPublication.Validate(assessment, [question], plan, Now)?.Code);
        assessment.MaxAttempts = 101;
        assessment.AvailableFrom = Now.AddDays(1);
        Assert.Null(AssessmentPublication.Validate(assessment, [question], plan, Now));
        assessment.AvailableUntil = assessment.AvailableFrom;
        Assert.Equal("assessment.invalid_publication_dates", AssessmentPublication.Validate(assessment, [question], plan, Now)?.Code);
    }

    private static AssessmentQuestion Question(int id, QuestionType type, JsonDocument key) => new()
    {
        Id = id, AssessmentId = 1, OrderIndex = id, QuestionType = type, Text = "Prompt", Points = 1, QuestionData = key
    };
}
