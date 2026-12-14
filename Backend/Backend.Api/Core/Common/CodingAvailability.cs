using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;

namespace Backend.Api.Core.Common;

internal static class CodingAvailability
{
    internal static Result<CodingSubmissionWindow> Normalize(CodingAvailabilityRequest request, CodingSubmissionWindow current)
    {
        if (!AvailabilityTimestamp.TryRead(request.AvailableFrom, current.AvailableFrom, out var opens) ||
            !AvailabilityTimestamp.TryRead(request.AvailableUntil, current.AvailableUntil, out var closes))
            return Result.Failure<CodingSubmissionWindow>("coding.invalid_dates",
                "Enter ISO opening and closing times with an explicit timezone and up to six fractional digits.");
        if (closes <= opens)
            return Result.Failure<CodingSubmissionWindow>("coding.invalid_dates", "Closing must be after opening.");
        return Result.Success(new CodingSubmissionWindow(opens, closes));
    }
}
