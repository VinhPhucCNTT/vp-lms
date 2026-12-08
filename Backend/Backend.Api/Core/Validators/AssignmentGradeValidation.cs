using System.Globalization;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;

namespace Backend.Api.Core.Validators;

internal static class AssignmentGradeValidation
{
    internal static Error? Validate(AssignmentGradeRequest request, out decimal score)
    {
        score = 0;
        if (request.Score.ValueKind != JsonValueKind.Number || !request.Score.TryGetDecimal(out score) ||
            score is < 0 or > 100 || !IsExactHundredth(request.Score.GetRawText().AsSpan()))
            return new Error("grade.invalid_score", "Enter a score from 0 to 100 in increments of 0.01.");

        if (request.FeedbackText is { Length: > 4000 })
            return new Error("grade.invalid_feedback", "Feedback must be 4,000 characters or fewer.");
        if (request.FeedbackText?.Contains('\0') == true)
            return new Error("grade.invalid_feedback", "Feedback cannot contain null characters.");

        return null;
    }

    // Decimal parsing can round tiny excess digits away. Check the JSON significand before accepting it.
    private static bool IsExactHundredth(ReadOnlySpan<char> number)
    {
        var exponentIndex = number.IndexOfAny('e', 'E');
        var significand = exponentIndex < 0 ? number : number[..exponentIndex];
        if (significand.IndexOfAny("123456789") < 0)
            return true;

        var exponent = 0;
        if (exponentIndex >= 0 && !int.TryParse(number[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out exponent))
            return false;

        var point = significand.IndexOf('.');
        var fractionalDigits = point < 0 ? 0 : significand.Length - point - 1;
        var significant = significand.TrimEnd('0');
        return (long)fractionalDigits - (significand.Length - significant.Length) - exponent <= 2;
    }
}
