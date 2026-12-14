using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Api.Services.Assessments.Graders;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Tests.Core;

public sealed class AssessmentQuestionAuthoringTests
{
    internal const string Choice = """{"options":[{"text":" One ","isCorrect":true},{"text":"Two","isCorrect":false}]}""";
    internal const string Select = """{"options":[{"text":"One","isCorrect":true},{"text":"Two","isCorrect":true},{"text":"Three","isCorrect":false}]}""";
    internal const string Short = """{"acceptedAnswers":["  Answer  ","Another"],"isCaseSensitive":false}""";
    internal const string FalseKey = """{"correctAnswer":false}""";

    [Fact]
    public void BankSnapshotOwnsExactGradingJsonAndRetainsProvenance()
    {
        const string original = """{"options":[{"id":"first","text":"Yes","isCorrect":true},{"id":"second","text":"No","isCorrect":false}]}""";
        using var document = JsonDocument.Parse(original);
        var source = new Question { Id = 11, Text = "Source prompt", QuestionType = QuestionType.MultipleChoice, QuestionData = document };
        var snapshot = AssessmentQuestionAuthoring.CopySnapshot(source, 2, 3, 1.5m, 4);
        Assert.NotNull(snapshot);
        using var savedDocument = snapshot.QuestionData;
        document.Dispose();
        Assert.Equal(original, savedDocument.RootElement.GetRawText());
        Assert.Equal((11L, 2L, 3L, 1.5m, 4), (snapshot.QuestionId, snapshot.AssessmentId, snapshot.GroupId, snapshot.Points, snapshot.OrderIndex));
        Assert.Equal("Source prompt", snapshot.Text);
        Assert.Equal(source.QuestionType, snapshot.QuestionType);
    }

    [Theory]
    [InlineData("MultipleChoice", Choice)]
    [InlineData("MultipleSelect", Select)]
    [InlineData("ShortAnswer", Short)]
    [InlineData("TrueFalse", FalseKey)]
    public void CanonicalContentSelectsAndGradesWithRealParticipationContracts(string type, string content)
    {
        var value = AssessmentQuestionAuthoring.Validate(Request(type, content), null).Value!;
        using var data = value.Content;
        Assert.Equal("Prompt", value.Prompt);
        var source = Row(value);
        var contract = ParticipationQuestion.Read(source.QuestionType, data)!;
        var plan = QuestionSelectionService.Validate(1, [source], []).Value!;
        Assert.Equal(1, plan.QuestionCount);
        Assert.Equal(2.25m, plan.AvailablePoints);
        using var publicData = contract.PublicData();
        Assert.DoesNotContain("isCorrect", publicData.RootElement.GetRawText());
        Assert.DoesNotContain("correctAnswer", publicData.RootElement.GetRawText());
        Assert.DoesNotContain("acceptedAnswers", publicData.RootElement.GetRawText());

        var ids = contract.Options.Select(o => o.Id).ToArray();
        Assert.All(ids, id => Assert.True(Guid.TryParseExact(id, "D", out _)));
        Assert.Equal(ids.Length, ids.Distinct().Count());
        (IQuestionGrader Grader, object Correct, object Wrong) sample = source.QuestionType switch
        {
            QuestionType.MultipleChoice => (new MultipleChoiceGrader(), new { selectedOptionId = ids[0] }, new { selectedOptionId = ids[1] }),
            QuestionType.MultipleSelect => (new MultipleSelectGrader(), new { selectedOptionIds = new[] { ids[1], ids[0] } },
                new { selectedOptionIds = new[] { ids[0] } }),
            QuestionType.ShortAnswer => (new ShortAnswerGrader(), new { text = " ANSWER " }, new { text = "An swer" }),
            _ => (new TrueFalseGrader(), new { value = false }, new { value = true })
        };
        using var correctData = JsonSerializer.SerializeToDocument(sample.Correct);
        using var wrongData = JsonSerializer.SerializeToDocument(sample.Wrong);
        Assert.True(sample.Grader.Grade(source, new AttemptAnswer { AnswerData = correctData }).Value!.IsCorrect);
        Assert.False(sample.Grader.Grade(source, new AttemptAnswer { AnswerData = wrongData }).Value!.IsCorrect);
    }

    [Theory]
    [InlineData("TrueFalse", "{}")]
    [InlineData("TrueFalse", """{"correctAnswer":false,"CorrectAnswer":true}""")]
    [InlineData("TrueFalse", """{"correctAnswer":"false"}""")]
    [InlineData("TrueFalse", """{"correctAnswer":false,"extra":0}""")]
    [InlineData("TrueFalse", """{"correctAnswer":null}""")]
    [InlineData("MultipleChoice", """{"options":[{"text":"One","isCorrect":false},{"text":"Two","isCorrect":false}]}""")]
    [InlineData("MultipleChoice", Select)]
    [InlineData("MultipleChoice", """{"options":[{"text":"One","isCorrect":true},{"text":"Two"}]}""")]
    [InlineData("MultipleSelect", """{"options":[{"text":"One","isCorrect":false},{"text":"Two","isCorrect":false}]}""")]
    [InlineData("MultipleSelect", """{"options":[{"id":"external","text":"One","isCorrect":true},{"text":"Two","isCorrect":false}]}""")]
    [InlineData("ShortAnswer", """{"acceptedAnswers":[" \u0000 "],"isCaseSensitive":false}""")]
    [InlineData("ShortAnswer", """{"acceptedAnswers":["\ud800"],"isCaseSensitive":false}""")]
    [InlineData("ShortAnswer", """{"acceptedAnswers":["   "],"isCaseSensitive":true}""")]
    [InlineData("ShortAnswer", """{"acceptedAnswers":["answer"]}""")]
    [InlineData("ShortAnswer", """{"acceptedAnswers":["Alpha\nBeta"],"isCaseSensitive":true}""")]
    [InlineData("ShortAnswer", """{"acceptedAnswers":["Alpha\rBeta"],"isCaseSensitive":false}""")]
    [InlineData("ShortAnswer", """{"acceptedAnswers":["Alpha\r\nBeta"],"isCaseSensitive":true}""")]
    [InlineData("Coding", FalseKey)]
    public void RejectsUnsupportedOrMalformedContent(string type, string content) =>
        Assert.False(AssessmentQuestionAuthoring.Validate(Request(type, content), null).IsSuccess);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShortTextTrimsLineEndingsOnlyAtEdgesAndPreservesMatching(bool caseSensitive)
    {
        var json = JsonSerializer.Serialize(new { acceptedAnswers = new[] { "\r\n Alpha  Beta \n\r" }, isCaseSensitive = caseSensitive });
        var parsed = AssessmentQuestionAuthoring.Validate(Request("ShortAnswer", json) with { Prompt = "Line 1\nLine 2" }, null).Value!;
        using var content = parsed.Content;
        Assert.Equal("Line 1\nLine 2", parsed.Prompt);
        Assert.Equal("Alpha  Beta", content.RootElement.GetProperty("acceptedAnswers")[0].GetString());
        var grader = new ShortAnswerGrader();
        using var same = JsonSerializer.SerializeToDocument(new { text = " Alpha  Beta " });
        using var differentCase = JsonSerializer.SerializeToDocument(new { text = "alpha  beta" });
        using var differentSpacing = JsonSerializer.SerializeToDocument(new { text = "Alpha Beta" });
        Assert.True(grader.Grade(Row(parsed), new AttemptAnswer { AnswerData = same }).Value!.IsCorrect);
        Assert.Equal(!caseSensitive, grader.Grade(Row(parsed), new AttemptAnswer { AnswerData = differentCase }).Value!.IsCorrect);
        Assert.False(grader.Grade(Row(parsed), new AttemptAnswer { AnswerData = differentSpacing }).Value!.IsCorrect);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("0.01", true)]
    [InlineData("0.001", false)]
    [InlineData("1.001", false)]
    [InlineData("1.2300", false)]
    [InlineData("999.99", true)]
    [InlineData("1000", false)]
    [InlineData("\"2\"", false)]
    [InlineData("1e2", false)]
    public void EnforcesExactPointBounds(string points, bool expected)
    {
        var result = AssessmentQuestionAuthoring.Validate(Request("TrueFalse", FalseKey, points), null);
        using var content = result.Value?.Content;
        Assert.Equal(expected, result.IsSuccess);
    }

    [Fact]
    public void EnforcesCanonicalStringAndCollectionBounds()
    {
        var request = Request("TrueFalse", FalseKey);
        var allowed = AssessmentQuestionAuthoring.Validate(request with { Prompt = new string('x', 4000) }, null);
        using var accepted = allowed.Value!.Content;
        Assert.False(AssessmentQuestionAuthoring.Validate(request with { Prompt = new string('x', 4001) }, null).IsSuccess);
        Assert.False(AssessmentQuestionAuthoring.Validate(request with { Prompt = "\0" }, null).IsSuccess);
        var content = JsonSerializer.Serialize(new { acceptedAnswers = Enumerable.Repeat("a", 21), isCaseSensitive = true });
        Assert.False(AssessmentQuestionAuthoring.Validate(Request("ShortAnswer", content), null).IsSuccess);
        content = JsonSerializer.Serialize(new { acceptedAnswers = new[] { new string('a', 501) }, isCaseSensitive = true });
        Assert.False(AssessmentQuestionAuthoring.Validate(Request("ShortAnswer", content), null).IsSuccess);
        var options = Enumerable.Range(1, 13).Select(index => new { text = "a", isCorrect = index == 1 });
        Assert.False(AssessmentQuestionAuthoring.Validate(Request("MultipleChoice", JsonSerializer.Serialize(new { options })), null).IsSuccess);
    }

    [Fact]
    public void PreservesSameQuestionLegacyIdsAndRejectsCarriedOrRepeatedReferences()
    {
        using var prior = JsonDocument.Parse("""
            {"options":[{"id":"old A","text":"One","isCorrect":true},{"id":"old B","text":"Two","isCorrect":false}]}
            """);
        var existing = new AssessmentQuestion { QuestionType = QuestionType.MultipleChoice, QuestionData = prior };
        const string change = """{"options":[{"id":"old B","text":"Updated","isCorrect":true},{"text":"New","isCorrect":false}]}""";
        var saved = AssessmentQuestionAuthoring.Validate(Request("MultipleChoice", change), existing).Value!;
        using var savedData = saved.Content;
        var options = ParticipationQuestion.Read(QuestionType.MultipleChoice, savedData)!.Options;
        Assert.Equal("old B", options[0].Id);
        Assert.True(Guid.TryParseExact(options[1].Id, "D", out _));
        Assert.False(AssessmentQuestionAuthoring.Validate(Request("MultipleSelect", change), existing).IsSuccess);
        var duplicate = change.Replace("\"text\":\"New\"", "\"id\":\"old B\",\"text\":\"New\"");
        Assert.False(AssessmentQuestionAuthoring.Validate(Request("MultipleChoice", duplicate), existing).IsSuccess);
    }

    internal static AssessmentQuestionWriteRequest Request(string type, string content, string points = "2.25") =>
        JsonSerializer.Deserialize<AssessmentQuestionWriteRequest>(
            $$"""{"type":"{{type}}","prompt":"  Prompt  ","points":{{points}},"content":{{content}}}""",
            AssessmentQuestionAuthoring.RequestJson)!;

    private static AssessmentQuestion Row(AuthoredQuestion value) => new()
    {
        Id = 1, AssessmentId = 1, Text = value.Prompt, Points = value.Points, QuestionData = value.Content, QuestionType = value.Type
    };
}
