using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;

namespace Backend.Api.Tests.Core;

public sealed class AssessmentManagementContractTests
{
    [Fact]
    public void CreationNormalizesTitleAndOffsetAndFingerprintsOriginalSettings()
    {
        var original = Parse("""
            {"title":"  Checkpoint  ","timeLimitMinutes":30,"maxAttempts":1,"showResults":true,
             "availableFrom":"2026-12-13T08:00:00.123456+07:00"}
            """);
        var equivalent = Parse("""
            {"title":"Checkpoint","description":null,"timeLimitMinutes":30,"maxAttempts":1,"showResults":true,
             "availableFrom":"2026-12-13T01:00:00.123456Z"}
            """);
        var settings = Assert.IsType<AssessmentSettings>(AssessmentSettings.Normalize(original).Value);
        Assert.Equal("Checkpoint", settings.Title);
        Assert.Empty(settings.Description);
        Assert.Equal(DateTimeKind.Utc, settings.AvailableFrom!.Value.Kind);
        Assert.Equal(1_234_560, settings.AvailableFrom.Value.Ticks % TimeSpan.TicksPerSecond);
        Assert.Equal(settings.Fingerprint(), AssessmentSettings.Normalize(equivalent).Value!.Fingerprint());
        Assert.Equal(64, settings.Fingerprint().Length);
        Assert.NotEqual(settings.Fingerprint(), (settings with { ShowResults = false }).Fingerprint());
        Assert.NotEqual(settings.Fingerprint(), (settings with { TimeLimitMinutes = 31 }).Fingerprint());
    }

    [Theory]
    [InlineData("{\"title\":\" \"}", "title")]
    [InlineData("{\"title\":\"Bad\\u0000title\"}", "title")]
    [InlineData("{\"description\":\"Bad\\u0000description\"}", "description")]
    [InlineData("{\"description\":\"\\ud800\"}", "description")]
    [InlineData("{\"timeLimitMinutes\":0}", "time_limit")]
    [InlineData("{\"timeLimitMinutes\":1441}", "time_limit")]
    [InlineData("{\"timeLimitMinutes\":1.5}", "time_limit")]
    [InlineData("{\"timeLimitMinutes\":\"30\"}", "time_limit")]
    [InlineData("{\"maxAttempts\":0}", "max_attempts")]
    [InlineData("{\"maxAttempts\":101}", "max_attempts")]
    [InlineData("{\"maxAttempts\":null}", "max_attempts")]
    [InlineData("{\"showResults\":null}", "show_results")]
    [InlineData("{\"showResults\":\"false\"}", "show_results")]
    [InlineData("{\"availableFrom\":\"2026-12-13T08:00:00\"}", "dates")]
    [InlineData("{\"availableFrom\":\"2026-12-13T08:00:00.1234567Z\"}", "dates")]
    [InlineData("{\"availableFrom\":\"2026-12-13T08:00:00+07:00\",\"availableUntil\":\"2026-12-13T01:00:00Z\"}", "dates")]
    public void EditRejectsExplicitInvalidValues(string json, string field)
    {
        var current = new AssessmentSettings("Existing", "", 30, 1, null, null, true);
        Assert.Equal($"assessment.invalid_{field}", AssessmentSettings.Normalize(Parse(json), current).Error?.Code);
    }

    [Fact]
    public void PartialEditPreservesLegacyValuesUntilExplicitlyChanged()
    {
        var opens = DateTime.UnixEpoch.AddHours(1);
        var current = new AssessmentSettings("Existing", "Keep this", 0, 140, opens, DateTime.UnixEpoch, true);
        var metadata = AssessmentSettings.Normalize(Parse("""{"title":"Renamed","description":null,"showResults":false}"""), current);
        Assert.Equal(current with { Title = "Renamed", Description = "", ShowResults = false }, metadata.Value);
        Assert.Equal("assessment.invalid_time_limit", AssessmentSettings.Normalize(Parse("""{"timeLimitMinutes":0}"""), current).Error?.Code);
        Assert.Equal("assessment.invalid_max_attempts", AssessmentSettings.Normalize(Parse("""{"maxAttempts":140}"""), current).Error?.Code);
        var updated = AssessmentSettings.Normalize(Parse("""{"timeLimitMinutes":1440,"maxAttempts":100,"availableUntil":null}"""), current);
        Assert.Equal(current with { TimeLimitMinutes = 1440, MaxAttempts = 100, AvailableUntil = null }, updated.Value);
        Assert.False(AssessmentSettings.Normalize(Parse("{}")).IsSuccess);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("creationFingerprint")]
    [InlineData("creationOperationId")]
    [InlineData("isPublished")]
    [InlineData("orderIndex")]
    [InlineData("questions")]
    public void SettingsRequestDisallowsUnsupportedFields(string field) =>
        Assert.Throws<JsonException>(() => Parse(JsonSerializer.Serialize(new Dictionary<string, string> { [field] = "invalid" })));

    [Fact]
    public void ManagementResponseSerializesOnlyTheDeclaredFieldsIncludingLegacyTiming()
    {
        var response = new ManagedAssessmentResponse("activity", "module", "Title", "Description", 1, true, null,
            double.NaN, 101, null, null, false, true, "0000000000000001");
        using var json = JsonSerializer.SerializeToDocument(response, JsonSerializerOptions.Web);
        Assert.Equal(new[] { "availableFrom", "availableUntil", "creationOperationId", "description", "id", "isPublished",
            "maxAttempts", "moduleId", "orderIndex", "passwordRequired", "revision", "showResults", "timeLimitMinutes", "title" },
            json.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("NaN", json.RootElement.GetProperty("timeLimitMinutes").GetString());
        Assert.Equal(response, json.Deserialize<ManagedAssessmentResponse>(JsonSerializerOptions.Web));
    }

    private static AssessmentSettingsRequest Parse(string json) =>
        JsonSerializer.Deserialize<AssessmentSettingsRequest>(json, JsonSerializerOptions.Web)!;
}
