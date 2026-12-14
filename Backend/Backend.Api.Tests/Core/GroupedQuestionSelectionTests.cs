using System.Text.Json;
using Backend.Api.Services.Assessments;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Tests.Core;

public sealed class GroupedQuestionSelectionTests
{
    [Fact]
    public void DrawUsesGroupOrderAndWeightsAndShufflesWithoutReplacement()
    {
        var questions = Enumerable.Range(1, 6).Select(i => Question(i, i <= 3 ? 1 : 2)).ToArray();
        var plan = QuestionSelectionService.Validate(1, questions, [Group(1, 1, 2, 3), Group(2, 0, 2, 2)]).Value!;
        Assert.Equal(4, plan.QuestionCount);
        Assert.Equal(10m, plan.AvailablePoints);
        var drawn = plan.Draw(new LastIndexRandom());
        Assert.Equal(new long[] { 6, 4, 3, 1 }, drawn.Select(q => q.QuestionId));
        Assert.Equal(new[] { 0, 1, 2, 3 }, drawn.Select(q => q.OrderIndex));
        Assert.Equal(new[] { 2m, 2m, 3m, 3m }, drawn.Select(q => q.Points));
    }

    [Fact]
    public void UngroupedQuestionsKeepConfiguredOrderAndPoints()
    {
        var first = Question(1, null);
        var second = Question(2, null);
        first.Points = 500;
        second.Points = 499.99m;
        var result = QuestionSelectionService.Validate(1, [second, first], []);
        Assert.True(result.IsSuccess);
        Assert.Equal(999.99m, result.Value!.AvailablePoints);
        var drawn = result.Value.Draw(new LastIndexRandom());
        Assert.Equal(new long[] { 1, 2 }, drawn.Select(q => q.QuestionId));
        Assert.Equal(new[] { 500m, 499.99m }, drawn.Select(q => q.Points));
        second.Points = 500;
        Assert.False(QuestionSelectionService.Validate(1, [first, second], []).IsSuccess);
    }

    [Fact]
    public void RetainedGroupsPermitUngroupedSelectionOnlyWhenLiveMembershipsAreCleared()
    {
        var question = Question(1, 1);
        question.Points = 6;
        var retained = Group(1, 0, 2, 5);
        retained.IsDeleted = true;
        Assert.Equal("assessment.invalid_groups", QuestionSelectionService.Validate(1, [question], [retained]).Error?.Code);

        question.GroupId = null;
        var deletedCandidate = Question(2, retained.Id);
        deletedCandidate.IsDeleted = true;
        var result = QuestionSelectionService.Validate(1, [question, deletedCandidate], [retained]);
        Assert.Equal(6m, Assert.Single(result.Value!.Draw(new Random(1))).Points);
        retained.IsDeleted = false;
        Assert.Equal("assessment.invalid_groups", QuestionSelectionService.Validate(1, [question], [retained]).Error?.Code);
    }

    [Theory]
    [InlineData("draw")]
    [InlineData("points")]
    [InlineData("precision")]
    [InlineData("insufficient")]
    [InlineData("deleted question")]
    [InlineData("missing group")]
    [InlineData("deleted group")]
    [InlineData("wrong assessment")]
    [InlineData("mixed")]
    [InlineData("unsupported")]
    [InlineData("malformed")]
    [InlineData("duplicate")]
    [InlineData("ambiguous order")]
    [InlineData("aggregate")]
    public void InvalidPoolConfigurationsFailDeterministically(string problem)
    {
        var a = Question(1, 1);
        var b = Question(2, 1);
        var groups = new List<AssessmentQuestionGroup> { Group(1, 0, 2, 5) };
        var group = groups[0];
        switch (problem)
        {
            case "draw": group.DrawCount = 0; break;
            case "points": group.PointsPerQuestion = 0; break;
            case "precision": group.PointsPerQuestion = 1.001m; break;
            case "insufficient": group.DrawCount = 3; break;
            case "deleted question": b.IsDeleted = true; break;
            case "missing group": groups.Clear(); break;
            case "deleted group": group.IsDeleted = true; break;
            case "wrong assessment": group.AssessmentId = 2; break;
            case "mixed": b.GroupId = null; break;
            case "unsupported": b.QuestionType = QuestionType.Coding; break;
            case "malformed": b.QuestionData = JsonDocument.Parse("{}"); break;
            case "duplicate": b.Id = a.Id; break;
            case "ambiguous order": groups.Add(Group(2, 0, 1, 1)); break;
            case "aggregate": group.PointsPerQuestion = 500; break;
        }
        Assert.False(QuestionSelectionService.Validate(1, [a, b], groups).IsSuccess);
    }

    private static AssessmentQuestion Question(int id, long? group) => new()
    {
        Id = id, AssessmentId = 1, GroupId = group, OrderIndex = id, Points = -1,
        QuestionType = QuestionType.ShortAnswer, QuestionData = JsonDocument.Parse("""{"acceptedAnswers":["answer"]}""")
    };

    private static AssessmentQuestionGroup Group(int id, int order, int draw, decimal points) => new()
    {
        Id = id, AssessmentId = 1, OrderIndex = order, DrawCount = draw, PointsPerQuestion = points
    };

    private sealed class LastIndexRandom : Random
    {
        public override int Next(int minValue, int maxValue) => maxValue - 1;
    }
}
