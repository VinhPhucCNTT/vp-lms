using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Sqids;

namespace Backend.Api.Tests.Core;

public sealed class CodingProblemContractTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void AcceptsOnlySourceAndProblemProfileIdentifier()
    {
        var request = JsonSerializer.Deserialize<ProblemSubmissionRequest>(
            """{"profileId":"encoded","sourceCode":"print(1)"}""", Json);
        Assert.Equal(new ProblemSubmissionRequest("encoded", "print(1)"), request);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ProblemSubmissionRequest>(
            """{"profileId":"encoded","sourceCode":"print(1)","runCmd":"override"}""", Json));
    }

    [Fact]
    public void ValidatesByteLimitAndRejectsInvalidSourceText()
    {
        Assert.Null(StudentSourceCode.Validate(new string('x', 65536)));
        Assert.Null(StudentSourceCode.Validate(new string('é', 32768)));
        Assert.Equal("judge.source_too_large", StudentSourceCode.Validate(new string('é', 32769))?.Code);
        Assert.Equal("judge.source_too_large", StudentSourceCode.Validate(new string('x', 65537))?.Code);
        foreach (var source in new[] { null, "", " \r\n", "a\0b", new string((char)0xd800, 1) })
            Assert.Equal("judge.invalid_source", StudentSourceCode.Validate(source)?.Code);
    }

    [Theory]
    [InlineData(SubmissionStatus.RuntimeError)]
    [InlineData(SubmissionStatus.TimeLimitExceeded)]
    [InlineData(SubmissionStatus.WrongAnswer)]
    public void CaseFailureSubtypesShareTheSamePublicVerdict(SubmissionStatus status)
    {
        Assert.Equal("Failed", StudentJudgeResult.Status(status));
        Assert.Null(StudentJudgeResult.Diagnostic(status));
    }

    [Fact]
    public void ResultShapeSeparatesHiddenOutcomesAndBoundsVisibleDiagnostics()
    {
        var sqids = new SqidsEncoder<long>();
        var visible = StudentJudgeResult.VisibleCase(sqids, 17, false, new string('x', 2500), "line\n\u001b\u202eend");
        Assert.Equal(sqids.Encode(17), visible.TestCaseId);
        Assert.Equal(2048, visible.Stdout!.Length);
        Assert.Equal("line\nend", visible.RuntimeDiagnostic);
        Assert.Equal("""{"outcome":"Failed"}""",
            JsonSerializer.Serialize(new HiddenProblemTestResultResponse(StudentJudgeResult.Outcome(false)), Json));
        Assert.Equal("Unevaluated", StudentJudgeResult.Outcome(null));
    }

    [Fact]
    public void OnlyTrustedFixedPythonProfilesAreEligible()
    {
        var profile = new CompilerProfile
        {
            Compiler = new Compiler
            {
                Language = ProgrammingLanguage.Python,
                SourceFileName = TrustedCompilerProfiles.PythonSourceFile,
                ApplicationName = TrustedCompilerProfiles.PythonExecutable
            },
            IsTrusted = true,
            RunCmd = TrustedCompilerProfiles.PythonRunCommand
        };
        var eligible = TrustedCompilerProfiles.Eligible.Compile();
        Assert.True(eligible(profile));
        profile.IsTrusted = false;
        Assert.False(eligible(profile));
        profile.IsTrusted = true;
        profile.IsDeleted = true;
        Assert.False(eligible(profile));
        profile.IsDeleted = false;
        profile.Compiler.Language = ProgrammingLanguage.Cpp;
        Assert.False(eligible(profile));
        profile.Compiler.Language = ProgrammingLanguage.Python;
        profile.RunCmd = "different-command";
        Assert.False(eligible(profile));
    }
}
