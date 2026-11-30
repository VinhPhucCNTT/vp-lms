using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments.Graders;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Tests.Core;

public sealed class AssessmentBaselineQuestionTests
{
    private const string Options = """
        {"Options":[{"Id":"one","Text":"First","IsCorrect":true},
        {"id":"two","text":"Second","isCorrect":false},{"id":"three","text":"Third","isCorrect":true}],
        "explanation":"Private explanation"}
        """;
    private const string TextKey = """{"AcceptedAnswers":[" Two Words ", "other"], "IsCaseSensitive":false}""";

    [Fact]
    public void MultipleSelectPublishesOnlyOptionIdsAndLabels()
    {
        using var data = JsonDocument.Parse(Options);
        using var projection = ParticipationQuestion.Read(QuestionType.MultipleSelect, data)!.PublicData();
        var property = Assert.Single(projection.RootElement.EnumerateObject());
        Assert.Equal("options", property.Name);
        Assert.Collection(property.Value.EnumerateArray(),
            option => AssertOption(option, "one", "First"),
            option => AssertOption(option, "two", "Second"),
            option => AssertOption(option, "three", "Third"));
    }

    [Fact]
    public void ShortTextPublishesNoGradingConfiguration()
    {
        using var data = JsonDocument.Parse(TextKey);
        using var projection = ParticipationQuestion.Read(QuestionType.ShortAnswer, data)!.PublicData();
        Assert.Empty(projection.RootElement.EnumerateObject());
    }

    [Theory]
    [InlineData(QuestionType.MultipleSelect, """{"options":[{"id":"a","text":"A","isCorrect":true}]}""")]
    [InlineData(QuestionType.MultipleSelect, """{"options":[{"text":"A","isCorrect":true},{"id":"b","text":"B"}]}""")]
    [InlineData(QuestionType.MultipleSelect, """{"options":[{"id":"a","text":"A","isCorrect":true},{"id":"a","text":"B"}]}""")]
    [InlineData(QuestionType.MultipleSelect, """{"options":[{"id":"a","text":"A","isCorrect":true},{"id":"b","text":" "}]}""")]
    [InlineData(QuestionType.MultipleSelect, """{"options":[{"id":"a","text":"A"},{"id":"b","text":"B"}]}""")]
    [InlineData(QuestionType.ShortAnswer, """{"acceptedAnswers":[]}""")]
    [InlineData(QuestionType.ShortAnswer, """{"acceptedAnswers":[" ",null]}""")]
    [InlineData(QuestionType.ShortAnswer, """{"acceptedAnswers":["a"],"isCaseSensitive":"true"}""")]
    [InlineData(QuestionType.ShortAnswer, """{"acceptedAnswers":["a"],"AcceptedAnswers":["b"]}""")]
    [InlineData(QuestionType.TrueFalse, """{"correctAnswer":true}""")]
    public void RejectsUnusableSourceContent(QuestionType type, string json)
    {
        using var data = JsonDocument.Parse(json);
        Assert.Null(ParticipationQuestion.Read(type, data));
    }

    [Theory]
    [InlineData(QuestionType.MultipleSelect, """{"selectedOptionIds":"one"}""")]
    [InlineData(QuestionType.MultipleSelect, """{"selectedOptionIds":["one",2]}""")]
    [InlineData(QuestionType.MultipleSelect, """{"selectedOptionIds":["one","one"]}""")]
    [InlineData(QuestionType.MultipleSelect, """{"selectedOptionIds":["ONE"]}""")]
    [InlineData(QuestionType.MultipleSelect, """{"selectedOptionIds":[],"isCorrect":true}""")]
    [InlineData(QuestionType.ShortAnswer, """{"text":null}""")]
    [InlineData(QuestionType.ShortAnswer, """{"text":["answer"]}""")]
    [InlineData(QuestionType.ShortAnswer, """{"text":"one","Text":"two"}""")]
    [InlineData(QuestionType.ShortAnswer, """{"text":"\u0000"}""")]
    [InlineData(QuestionType.ShortAnswer, """{"text":"\ud800"}""")]
    [InlineData(QuestionType.ShortAnswer, """{"\ud800":"answer"}""")]
    [InlineData(QuestionType.ShortAnswer, """{"selectedOptionId":"one"}""")]
    public void RejectsInvalidAnswers(QuestionType type, string json)
    {
        using var data = JsonDocument.Parse(type == QuestionType.ShortAnswer ? TextKey : Options);
        using var answer = JsonDocument.Parse(json);
        Assert.Null(ParticipationQuestion.Read(type, data)!.ReadAnswer(answer));
    }

    [Fact]
    public void ReorderedSelectionsProduceEquivalentCanonicalAnswers()
    {
        using var data = JsonDocument.Parse(Options);
        var contract = ParticipationQuestion.Read(QuestionType.MultipleSelect, data)!;
        using var first = JsonDocument.Parse("""{"SelectedOptionIds":["three","one"]}""");
        using var second = JsonDocument.Parse("""{"selectedOptionIds":["one","three"]}""");
        var answer = contract.ReadAnswer(first)!;
        Assert.True(ParticipationQuestion.Equivalent(answer, contract.ReadAnswer(second)));
        using var normalized = ParticipationQuestion.WriteAnswer(answer);
        Assert.Equal("""{"selectedOptionIds":["one","three"]}""", normalized.RootElement.GetRawText());
    }

    [Theory]
    [InlineData("""{"selectedOptionIds":["three","one"]}""", true)]
    [InlineData("""{"SelectedOptionIds":["one"]}""", false)]
    [InlineData("""{"selectedOptionIds":["one","two","three"]}""", false)]
    [InlineData("""{"selectedOptionIds":[]}""", false)]
    [InlineData(null, false)]
    public void MultipleSelectGradesTheExactSet(string? json, bool correct) =>
        AssertGrade(new MultipleSelectGrader(), Options, json, correct);

    [Theory]
    [InlineData(false, """{"Text":"  TWO WORDS  "}""", true)]
    [InlineData(false, """{"text":" OTHER "}""", true)]
    [InlineData(true, """{"text":"  Two Words  "}""", true)]
    [InlineData(true, """{"text":"two words"}""", false)]
    [InlineData(false, """{"text":"two  words"}""", false)]
    [InlineData(false, """{"text":"  \t "}""", false)]
    [InlineData(false, null, false)]
    public void ShortTextGradesTrimmedExactMatchesOnly(bool caseSensitive, string? json, bool correct) =>
        AssertGrade(new ShortAnswerGrader(), TextKey.Replace("false", caseSensitive ? "true" : "false"), json, correct);

    [Theory]
    [InlineData("""{"Text":"  Two Words  "}""", "  Two Words  ")]
    [InlineData("""{"text":"  \t "}""", "")]
    public void ShortTextKeepsOriginalNonblankTextAndCanonicalizesClears(string submitted, string expected)
    {
        using var data = JsonDocument.Parse(TextKey);
        using var answer = JsonDocument.Parse(submitted);
        var contract = ParticipationQuestion.Read(QuestionType.ShortAnswer, data)!;
        using var normalized = ParticipationQuestion.WriteAnswer(contract.ReadAnswer(answer)!);
        var field = Assert.Single(normalized.RootElement.EnumerateObject());
        Assert.Equal("text", field.Name);
        Assert.Equal(expected, field.Value.GetString());
    }

    private static void AssertOption(JsonElement option, string id, string text)
    {
        Assert.Equal(2, option.EnumerateObject().Count());
        Assert.Equal(id, option.GetProperty("id").GetString());
        Assert.Equal(text, option.GetProperty("text").GetString());
    }

    private static void AssertGrade(IQuestionGrader grader, string key, string? json, bool correct)
    {
        using var data = JsonDocument.Parse(key);
        using var answer = json is null ? null : JsonDocument.Parse(json);
        var result = grader.Grade(new AssessmentQuestion { QuestionData = data, QuestionType = grader.Type, Points = 7 },
            answer is null ? null : new AttemptAnswer { AnswerData = answer });
        Assert.True(result.IsSuccess);
        Assert.Equal(correct, result.Value!.IsCorrect);
        Assert.Equal(correct ? 7 : 0, result.Value.EarnedPoints);
    }
}
