using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backend.Api.Core.Types;

namespace Backend.Api.Core.Common;

public sealed partial record AssessmentSettings(string Title, string Description, double TimeLimitMinutes,
    int MaxAttempts, DateTime? AvailableFrom, DateTime? AvailableUntil, bool ShowResults)
{
    internal static Result<AssessmentSettings> Normalize(AssessmentSettingsRequest request, AssessmentSettings? current = null)
    {
        var title = Missing(request.Title) ? current?.Title : Text(request.Title)?.Trim();
        if ((current is null || !Missing(request.Title)) &&
            (string.IsNullOrEmpty(title) || title.Length > CourseMetadata.MaxTitleLength || title.Contains('\0')))
            return Invalid("title", "Enter a title from 1 to 200 characters.");

        var description = Missing(request.Description) ? current?.Description ?? ""
            : request.Description.ValueKind == JsonValueKind.Null ? "" : Text(request.Description);
        if (!Missing(request.Description) &&
            (description is null || description.Length > LessonText.MaxMarkdownLength || description.Contains('\0')))
            return Invalid("description", "Enter up to 100,000 description characters without null characters.");

        var minutes = current?.TimeLimitMinutes ?? 0;
        if (current is null || !Missing(request.TimeLimitMinutes))
        {
            if (!IntegerInRange(request.TimeLimitMinutes, 1440, out var supplied))
                return Invalid("time_limit", "Enter a whole time limit from 1 to 1,440 minutes.");
            minutes = supplied;
        }

        var attempts = current?.MaxAttempts ?? 0;
        if ((current is null || !Missing(request.MaxAttempts)) && !IntegerInRange(request.MaxAttempts, 100, out attempts))
            return Invalid("max_attempts", "Enter a maximum from 1 to 100 attempts.");

        if (!TryDate(request.AvailableFrom, current?.AvailableFrom, out var opens) ||
            !TryDate(request.AvailableUntil, current?.AvailableUntil, out var closes))
            return Invalid("dates", "Enter ISO opening and closing times with an explicit timezone and up to six fractional digits.");
        if ((current is null || !Missing(request.AvailableFrom) || !Missing(request.AvailableUntil)) && closes <= opens)
            return Invalid("dates", "Closing must be after opening.");

        var showResults = current?.ShowResults ?? false;
        if (current is null || !Missing(request.ShowResults))
        {
            if (request.ShowResults.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return Invalid("show_results", "Choose whether students can see results.");
            showResults = request.ShowResults.GetBoolean();
        }

        return Result.Success(new AssessmentSettings(title!, description!, minutes, attempts, opens, closes, showResults));
    }

    internal string Fingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Format = "assessment:v1", Title, Description, TimeLimitMinutes, MaxAttempts, AvailableFrom, AvailableUntil, ShowResults
    })));

    private static bool Missing(JsonElement value) => value.ValueKind == JsonValueKind.Undefined;

    private static bool IntegerInRange(JsonElement value, int maximum, out int number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number) && number >= 1 && number <= maximum;
    }

    private static string? Text(JsonElement value)
    {
        try
        {
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool TryDate(JsonElement value, DateTime? current, out DateTime? date)
    {
        date = Missing(value) ? current : null;
        if (Missing(value) || value.ValueKind == JsonValueKind.Null)
            return true;
        if (Text(value) is not { } text || !TimestampPattern().IsMatch(text) ||
            !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return false;
        date = parsed.UtcDateTime;
        return date != DateTime.MinValue && date != DateTime.MaxValue;
    }

    private static Result<AssessmentSettings> Invalid(string field, string message) =>
        Result.Failure<AssessmentSettings>($"assessment.invalid_{field}", message);

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,6})?(?:Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampPattern();
}
