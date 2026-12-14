using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;

namespace Backend.Api.Tests.Core;

public sealed class CodingAvailabilityTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateTime Opens = new(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Closes = Opens.AddHours(1);

    [Theory]
    [InlineData(true, true, -1, SubmissionWindowState.NotYetOpen)]
    [InlineData(true, true, 0, SubmissionWindowState.Open)]
    [InlineData(true, true, 59, SubmissionWindowState.Open)]
    [InlineData(true, true, 60, SubmissionWindowState.Closed)]
    [InlineData(true, false, -1, SubmissionWindowState.NotYetOpen)]
    [InlineData(true, false, 60, SubmissionWindowState.Open)]
    [InlineData(false, true, -1, SubmissionWindowState.Open)]
    [InlineData(false, true, 60, SubmissionWindowState.Closed)]
    [InlineData(false, false, 60, SubmissionWindowState.Open)]
    public void EvaluatesOptionalBounds(bool hasOpening, bool hasClosing, int minutes, SubmissionWindowState expected)
    {
        var window = new CodingSubmissionWindow(hasOpening ? Opens : null, hasClosing ? Closes : null);
        Assert.Equal(expected, window.StateAt(Opens.AddMinutes(minutes)));
    }

    [Fact]
    public void NormalizesOffsetsAndPreservesDatabasePrecision()
    {
        var expected = new CodingSubmissionWindow(Opens.AddTicks(1_234_560), Closes);
        var offset = Normalize("""{"availableFrom":"2026-12-15T15:00:00.123456+07:00"}""");
        var utc = Normalize("""{"availableFrom":"2026-12-15T08:00:00.123456Z"}""");
        Assert.True(offset.IsSuccess);
        Assert.True(utc.IsSuccess);
        Assert.Equal(expected, offset.Value);
        Assert.Equal(expected, utc.Value);
        Assert.Equal(DateTimeKind.Utc, offset.Value.AvailableFrom!.Value.Kind);
    }

    [Fact]
    public void DistinguishesOmissionFromExplicitClearing()
    {
        Assert.Equal(new CodingSubmissionWindow(Opens, Closes), Normalize("{}").Value);
        Assert.Equal(new CodingSubmissionWindow(null, Closes), Normalize("""{"availableFrom":null}""").Value);
        Assert.Equal(new CodingSubmissionWindow(Opens, null), Normalize("""{"availableUntil":null}""").Value);
        Assert.Equal(new CodingSubmissionWindow(null, null),
            Normalize("""{"availableFrom":null,"availableUntil":null}""").Value);
    }

    [Theory]
    [InlineData("""{"availableFrom":"2026-12-15T08:00:00"}""")]
    [InlineData("""{"availableFrom":"2026-12-15T08:00:00.1234567Z"}""")]
    [InlineData("""{"availableFrom":"2026-02-31T08:00:00Z"}""")]
    [InlineData("""{"availableFrom":123}""")]
    [InlineData("""{"availableFrom":""}""")]
    [InlineData("""{"availableFrom":"0001-01-01T00:00:00Z"}""")]
    [InlineData("""{"availableFrom":"2026-12-15T16:00:00+07:00"}""")]
    [InlineData("""{"availableUntil":"2026-12-15T07:59:59Z"}""")]
    public void RejectsMalformedTimesAndInvalidEffectiveRanges(string body)
    {
        var result = Normalize(body);
        Assert.False(result.IsSuccess);
        Assert.Equal("coding.invalid_dates", result.Error?.Code);
    }

    private static Result<CodingSubmissionWindow> Normalize(string body) =>
        CodingAvailability.Normalize(JsonSerializer.Deserialize<CodingAvailabilityRequest>(body, Json)!, new(Opens, Closes));
}
