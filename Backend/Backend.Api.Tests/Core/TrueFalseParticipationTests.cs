using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments.Graders;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Tests.Core;

public sealed class TrueFalseParticipationTests
{
    [Theory]
    [InlineData("""{"correctAnswer":true}""", """{"Value":true}""", true)]
    [InlineData("""{"CorrectAnswer":false}""", """{"Value":false}""", false)]
    public void ExplicitBooleansRoundTripAndEarnFullCredit(string key, string payload, bool value)
    {
        using var data = JsonDocument.Parse(key);
        using var input = JsonDocument.Parse(payload);
        var contract = ParticipationQuestion.Read(QuestionType.TrueFalse, data)!;
        var answer = contract.ReadAnswer(input)!;
        Assert.Equal(value, answer.Value);
        using var canonical = ParticipationQuestion.WriteAnswer(answer);
        Assert.Equal(value ? """{"value":true}""" : """{"value":false}""", canonical.RootElement.GetRawText());
        Assert.True(ParticipationQuestion.Equivalent(answer, contract.ReadAnswer(canonical)));
        Assert.False(ParticipationQuestion.Equivalent(answer, new AttemptAnswerData(Value: !value)));
        using var projection = contract.PublicData();
        Assert.Empty(projection.RootElement.EnumerateObject());
        var result = new TrueFalseGrader().Grade(Question(data), new AttemptAnswer { AnswerData = canonical });
        Assert.True(result.Value!.IsCorrect);
        Assert.Equal(9m, result.Value.EarnedPoints);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"correctAnswer":null}""")]
    [InlineData("""{"correctAnswer":"false"}""")]
    [InlineData("""{"correctAnswer":0}""")]
    [InlineData("""{"correctAnswer":true,"CorrectAnswer":false}""")]
    [InlineData("""{"correctAnswer":false,"extra":true}""")]
    public void MalformedOrAmbiguousKeysAreUnavailable(string key)
    {
        using var data = JsonDocument.Parse(key);
        Assert.Null(ParticipationQuestion.Read(QuestionType.TrueFalse, data));
        Assert.False(new TrueFalseGrader().Grade(Question(data), null).IsSuccess);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("false")]
    [InlineData("""{"value":null}""")]
    [InlineData("""{"value":"false"}""")]
    [InlineData("""{"value":false,"extra":false}""")]
    [InlineData("""{"value":false,"Value":false}""")]
    public void MalformedAnswersAreRejected(string payload)
    {
        using var data = JsonDocument.Parse("""{"correctAnswer":false}""");
        using var input = JsonDocument.Parse(payload);
        Assert.Null(ParticipationQuestion.Read(QuestionType.TrueFalse, data)!.ReadAnswer(input));
        Assert.False(new TrueFalseGrader().Grade(Question(data), new AttemptAnswer { AnswerData = input }).IsSuccess);
    }

    [Fact]
    public void SkippingAFalseKeyAndChoosingTheWrongValueEarnZero()
    {
        using var data = JsonDocument.Parse("""{"correctAnswer":false}""");
        using var wrong = JsonDocument.Parse("""{"value":true}""");
        var grader = new TrueFalseGrader();
        foreach (var answer in new AttemptAnswer?[] { null, new() { AnswerData = wrong } })
        {
            var result = grader.Grade(Question(data), answer);
            Assert.False(result.Value!.IsCorrect);
            Assert.Equal(0, result.Value.EarnedPoints);
        }
    }

    private static AssessmentQuestion Question(JsonDocument data) =>
        new() { QuestionType = QuestionType.TrueFalse, Points = 9, QuestionData = data };
}
