using Backend.Api.Core.Common;
using Backend.Api.Core.Types;

namespace Backend.Api.Tests.Core;

public sealed class CodingAuthoringTests
{
    [Fact]
    public void CaseBytesUseStrictUtf8AndPermitEmptyStrings()
    {
        const int bound = 16 * 1024;
        Assert.True(CodingAuthoring.ValidCaseText(""));
        Assert.True(CodingAuthoring.ValidCaseText(new string('é', bound / 2)));
        Assert.False(CodingAuthoring.ValidCaseText(new string('é', bound / 2 + 1)));
        Assert.False(CodingAuthoring.ValidCaseText("\0"));
        Assert.False(CodingAuthoring.ValidCaseText("\ud800"));
        Assert.False(CodingAuthoring.ValidCaseText(null));
    }

    [Fact]
    public void DraftSettingsPreserveMarkdownAndRequireNamedDifficulty()
    {
        var draft = new CodingDraftRequest(null, " Title ", "  \n", "", "Easy", null);
        var settings = Assert.IsType<CodingAuthoring.Settings>(CodingAuthoring.Normalize(draft));
        Assert.Equal("Title", settings.Title);
        Assert.Equal("  \n", settings.Statement);
        Assert.Equal("", settings.Constraints);
        Assert.Null(CodingAuthoring.Normalize(draft with { Difficulty = "1" }));
        Assert.Null(CodingAuthoring.Normalize(draft with { Title = " " }));
    }
}
