using Backend.Api.Services.Assessments;

namespace Backend.Api.Tests.Core;

public sealed class QuestionBankMetadataTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \t")]
    [InlineData("Bank\0name")]
    public void RejectsInvalidNames(string? name) =>
        Assert.Equal("question_bank.invalid_name", QuestionBankService.ValidateMetadata(name, null).Error?.Code);

    [Fact]
    public void TrimsMetadataAndValidatesUtf16Limits()
    {
        var name = string.Concat(Enumerable.Repeat("🔬", 100));
        var description = new string('a', 2000);
        Assert.Equal((name, description), QuestionBankService.ValidateMetadata($" {name} ", $" {description} ").Value);
        Assert.Equal(("Bank", (string?)null), QuestionBankService.ValidateMetadata(" Bank ", " \t ").Value);
        Assert.Equal("question_bank.invalid_name", QuestionBankService.ValidateMetadata(name + "a", null).Error?.Code);
        Assert.Equal("question_bank.invalid_description",
            QuestionBankService.ValidateMetadata(name, description + "a").Error?.Code);
        Assert.Equal("question_bank.invalid_description", QuestionBankService.ValidateMetadata(name, "A\0B").Error?.Code);
    }
}
