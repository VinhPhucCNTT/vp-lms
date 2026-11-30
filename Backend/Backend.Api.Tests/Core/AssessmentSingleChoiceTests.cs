using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Api.Services.Assessments.Graders;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Tests.Core;

public sealed class AssessmentSingleChoiceTests
{
    private const string QuestionJson = """
        {"Options":[{"Id":"one","Text":"First","IsCorrect":true},{"Id":"two","Text":"Second","IsCorrect":false}]}
        """;

    [Fact]
    public void PublicChoicesUseCamelCaseAndExcludeKeys()
    {
        using var json = JsonDocument.Parse(QuestionJson);
        var question = Assert.IsType<MultipleChoiceQuestion>(SingleChoiceContract.ReadQuestion(json));
        using var publicData = SingleChoiceContract.PublicData(question);
        var option = publicData.RootElement.GetProperty("options")[0];
        Assert.Equal("one", option.GetProperty("id").GetString());
        Assert.Equal("First", option.GetProperty("text").GetString());
        Assert.Equal(2, option.EnumerateObject().Count());
    }

    [Theory]
    [InlineData("{\"selectedOptionId\":\"two\"}", "two")]
    [InlineData("{\"SelectedOptionId\":\"one\"}", "one")]
    [InlineData("{\"selectedOptionId\":\"ONE\"}", null)]
    [InlineData("{\"selectedOptionId\":2}", null)]
    [InlineData("{\"selectedOptionId\":\"one\",\"isCorrect\":true}", null)]
    [InlineData("{\"selectedOptionId\":\"one\",\"SelectedOptionId\":\"two\"}", null)]
    [InlineData("[]", null)]
    [InlineData("null", null)]
    public void ValidatesAndNormalizesAnswerShape(string submitted, string? expected)
    {
        using var data = JsonDocument.Parse(QuestionJson);
        using var answer = JsonDocument.Parse(submitted);
        var question = SingleChoiceContract.ReadQuestion(data)!;
        var selected = SingleChoiceContract.ReadAnswer(answer, question);
        Assert.Equal(expected, selected);
        if (selected is not null)
        {
            using var normalized = SingleChoiceContract.WriteAnswer(selected);
            Assert.Equal(expected, normalized.RootElement.GetProperty("selectedOptionId").GetString());
        }
    }

    [Theory]
    [InlineData("{\"options\":[{\"text\":\"One\",\"isCorrect\":true},{\"id\":\"two\",\"text\":\"Two\"}]}")]
    [InlineData("{\"options\":[{\"id\":\"same\",\"text\":\"One\",\"isCorrect\":true},{\"id\":\"same\",\"text\":\"Two\"}]}")]
    [InlineData("{\"options\":[{\"id\":\"one\",\"text\":\"One\"},{\"id\":\"two\",\"text\":\"Two\"}]}")]
    public void RejectsUnusableQuestionContent(string raw)
    {
        using var json = JsonDocument.Parse(raw);
        Assert.Null(SingleChoiceContract.ReadQuestion(json));
    }

    [Fact]
    public void GradesCorrectWrongAndSkippedAnswersUsingPersistedWeights()
    {
        using var json = JsonDocument.Parse(QuestionJson);
        using var correct = SingleChoiceContract.WriteAnswer("one");
        using var wrong = SingleChoiceContract.WriteAnswer("two");
        var source = new AssessmentQuestion { Points = 50, QuestionType = QuestionType.MultipleChoice, QuestionData = json };
        var attempt = new AssessmentAttempt
        {
            Questions =
            [
                new() { AssessmentQuestion = source, Points = 2, Answer = new AttemptAnswer { AnswerData = correct } },
                new() { AssessmentQuestion = source, Points = 3, Answer = new AttemptAnswer { AnswerData = wrong } },
                new() { AssessmentQuestion = source, Points = 5 }
            ]
        };

        Assert.True(new AssessmentGradingService([new MultipleChoiceGrader()]).Grade(attempt, DateTime.UtcNow).IsSuccess);
        Assert.Equal(new AssessmentAggregateResult(1, 3, 2, 10, 2), AssessmentAggregateResult.From(attempt));
    }
}
