using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Backend.Api.Core.Common;

internal static partial class AvailabilityTimestamp
{
    internal static bool TryRead(JsonElement value, DateTime? current, out DateTime? date)
    {
        date = value.ValueKind == JsonValueKind.Undefined ? current : null;
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;
        if (value.ValueKind != JsonValueKind.String)
            return false;
        try
        {
            if (value.GetString() is not { } text || !TimestampPattern().IsMatch(text) ||
                !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return false;
            date = parsed.UtcDateTime;
            return date != DateTime.MinValue && date != DateTime.MaxValue;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // PostgreSQL timestamps have microsecond precision.
    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,6})?(?:Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampPattern();
}
