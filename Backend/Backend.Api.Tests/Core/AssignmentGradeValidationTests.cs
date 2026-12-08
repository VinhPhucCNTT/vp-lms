using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Api.Core.Validators;

namespace Backend.Api.Tests.Core;

public class AssignmentGradeValidationTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("0", 0)]
    [InlineData("72.25", 72.25)]
    [InlineData("100.000", 100)]
    [InlineData("1e-2", 0.01)]
    [InlineData("7250e-2", 72.5)]
    public void AcceptsExactlyRepresentableScores(string input, double expected)
    {
        var request = Read("{\"score\":" + input + "}");
        Assert.Null(AssignmentGradeValidation.Validate(request, out var score));
        Assert.Equal((decimal)expected, score);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"score\":null}")]
    [InlineData("{\"score\":\"10\"}")]
    [InlineData("{\"score\":-0.01}")]
    [InlineData("{\"score\":100.01}")]
    [InlineData("{\"score\":25.001}")]
    [InlineData("{\"score\":1.00000000000000000000000000001}")]
    [InlineData("{\"score\":1e-50}")]
    public void RejectsMissingAndInexactScores(string input) =>
        Assert.Equal("grade.invalid_score", AssignmentGradeValidation.Validate(Read(input), out _)?.Code);

    [Fact]
    public void FeedbackLengthAndStorageCompatibilityAreValidated()
    {
        var request = Read("{\"score\":0}");
        Assert.Null(AssignmentGradeValidation.Validate(request with { FeedbackText = new string('x', 4000) }, out _));
        Assert.Equal("grade.invalid_feedback", AssignmentGradeValidation.Validate(
            request with { FeedbackText = new string('x', 4001) }, out _)?.Code);
        Assert.Equal("grade.invalid_feedback", AssignmentGradeValidation.Validate(
            request with { FeedbackText = "before\0after" }, out _)?.Code);
    }

    private static AssignmentGradeRequest Read(string json) => JsonSerializer.Deserialize<AssignmentGradeRequest>(json, Json)!;
}
