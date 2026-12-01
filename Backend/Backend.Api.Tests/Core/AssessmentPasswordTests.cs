using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Persistence.Entities.Content;

namespace Backend.Api.Tests.Core;

public sealed class AssessmentPasswordTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void StartRequestAllowsAnEmptyObjectAndPreservesExactPasswordText()
    {
        var empty = JsonSerializer.Deserialize<StartAssessmentRequest>("{}", Web)!;
        Assert.Null(empty.Password);
        Assert.Null(empty.PreviousAttemptSqid);
        var provided = JsonSerializer.Deserialize<StartAssessmentRequest>(
            """{"password":"  Exact Case  ","previousAttemptSqid":"abc"}""", Web)!;
        Assert.Equal("  Exact Case  ", provided.Password);
        Assert.Equal("abc", provided.PreviousAttemptSqid);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"password":true}""")]
    [InlineData("""{"previousAttemptSqid":42}""")]
    [InlineData("""{"accessPasswordHash":"unsupported field"}""")]
    public void InvalidRequestShapesFailJsonBinding(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<StartAssessmentRequest>(json, Web));

    [Fact]
    public void Argon2UsesDistinctSaltsAndVerifiesOnlyExactPasswords()
    {
        const string password = "  Exact Case  ";
        var first = AssessmentPassword.Hash(password);
        var second = AssessmentPassword.Hash(password);
        Assert.StartsWith("$argon2id$", first);
        Assert.NotEqual(first, second);
        Assert.True(AssessmentPassword.Verify(first, password));
        Assert.False(AssessmentPassword.Verify(first, password.Trim()));
        Assert.False(AssessmentPassword.Verify(first, password.ToLowerInvariant()));
        Assert.Null(AssessmentPassword.Hash(""));
        Assert.True(AssessmentPassword.Verify(AssessmentPassword.Hash("  "), "  "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("exact")]
    [InlineData("$argon2id$v=19$m=99999999,t=3,p=1$salt$hash")]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=1$!invalid$format")]
    public void UnknownOrMalformedCredentialFormatsFailClosed(string? encoded) =>
        Assert.False(AssessmentPassword.Verify(encoded, "exact"));

    [Fact]
    public void StatusRevealsOnlyWhetherProtectionIsConfigured()
    {
        var assessment = new Assessment();
        Assert.False(AssessmentPassword.IsConfigured(assessment));
        assessment.AccessPassword = "$argon2id$legacy-plaintext";
        Assert.True(AssessmentPassword.IsConfigured(assessment));
        Assert.False(AssessmentPassword.Verify(assessment.AccessPasswordHash, assessment.AccessPassword));
        assessment.AccessPassword = null;
        assessment.AccessPasswordHash = "invalid-stored-hash";
        Assert.True(AssessmentPassword.IsConfigured(assessment));
        Assert.Equal("""{"passwordRequired":true}""",
            JsonSerializer.Serialize(new AssessmentPasswordStatus(AssessmentPassword.IsConfigured(assessment)), Web));
        Assert.DoesNotContain("accessPassword", JsonSerializer.Serialize(assessment, Web));
    }
}
