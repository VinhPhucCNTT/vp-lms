using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Judge;

namespace Backend.Api.Tests.Core;

public sealed class CodingAuthoringTests
{
    [Fact]
    public void ApprovedLanguagesDefaultAndNormalizeWithoutPermittingUnknownOrDuplicateChoices()
    {
        Assert.Equal(new[] { ProgrammingLanguage.Python }, CodingAuthoring.NormalizeLanguages(null));
        Assert.Equal(new[] { ProgrammingLanguage.C, ProgrammingLanguage.Cpp, ProgrammingLanguage.Python },
            CodingAuthoring.NormalizeLanguages(["Python", "Cpp", "C"]));
        Assert.Null(CodingAuthoring.NormalizeLanguages([]));
        Assert.Null(CodingAuthoring.NormalizeLanguages(["Cpp", "Cpp"]));
        Assert.Null(CodingAuthoring.NormalizeLanguages(["cpp"]));
    }

    [Fact]
    public void CompileFeedbackUsesExistingBoundedSanitizerAndGenericFallback()
    {
        Assert.Equal("The program could not be compiled.", StudentJudgeResult.Diagnostic(SubmissionStatus.CompilationError));
        Assert.Equal(new string('x', 2047),
            StudentJudgeResult.Diagnostic(SubmissionStatus.CompilationError, "\u001b" + new string('x', 2500)));
        Assert.Null(StudentJudgeResult.Diagnostic(SubmissionStatus.RuntimeError, "private"));
    }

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
