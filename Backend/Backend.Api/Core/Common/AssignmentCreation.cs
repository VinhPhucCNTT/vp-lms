using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;

namespace Backend.Api.Core.Common;

public sealed partial record AssignmentCreation(
    LessonText Text, SubmissionType Mode, string[]? AllowedExtensions, int MaxFileSizeKb,
    int? MaxFileCount, int? MinTextLength, int? MaxTextLength, DateTime? OpenDate, DateTime? CloseDate)
{
    internal static Result<LessonText> NormalizeText(string? title, string? markdown)
    {
        var result = LessonText.Normalize(title, markdown);
        return result.Error is { } error
            ? Result.Failure<LessonText>(error with { Code = error.Code.Replace("lesson.", "assignment.") })
            : result;
    }

    internal static Result<AssignmentCreation> Normalize(AssignmentCreateRequest request, int maxFileKb, int maxText)
    {
        var text = NormalizeText(request.Title, request.ContentMarkdown);
        if (text.Value is not { } content)
            return Result.Failure<AssignmentCreation>(text.Error!);
        if (request.SubmissionType is not (nameof(SubmissionType.Text) or nameof(SubmissionType.File) or nameof(SubmissionType.Both)))
            return Invalid("submission_type", "Choose Text, File, or Text or files, or both.");

        var mode = Enum.Parse<SubmissionType>(request.SubmissionType);
        var acceptsText = mode != SubmissionType.File;
        var acceptsFiles = mode != SubmissionType.Text;
        if (acceptsText && (request.MinTextLength < 0 || request.MinTextLength > maxText ||
            request.MaxTextLength is <= 0 || request.MaxTextLength > maxText ||
            request.MinTextLength > request.MaxTextLength))
            return Invalid("text_limits", $"Set a nonnegative text minimum and a positive maximum up to {maxText:N0} characters. The minimum cannot exceed the maximum.");

        if (acceptsFiles && (request.MaxFileSizeKb is null or <= 0 || request.MaxFileSizeKb > maxFileKb ||
            request.MaxFileCount is <= 0))
            return Invalid("file_limits", $"Set a positive size up to {maxFileKb:N0} KB per file and a positive count if limited.");

        string[]? extensions = null;
        if (acceptsFiles && request.AllowedExtensions is { } supplied)
        {
            if (supplied.Length is 0 or > 100 ||
                supplied.Any(extension => extension is null || !ExtensionPattern().IsMatch(extension.Trim())))
                return Invalid("extensions", "Enter 1 to 100 extensions such as .pdf or .txt, or allow any extension.");
            extensions = supplied.Select(extension => extension!.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        }

        if (!TryUtc(request.OpenDate, out var open) || !TryUtc(request.CloseDate, out var close))
            return Invalid("dates", "Use ISO dates with an explicit timezone for opening and closing.");
        if (close <= open)
            return Invalid("dates", "Closing must be after opening.");

        // Inapplicable input does not become a stored setting or affect the creation identity.
        return Result.Success(new AssignmentCreation(content, mode, extensions,
            acceptsFiles ? request.MaxFileSizeKb!.Value : 0, acceptsFiles ? request.MaxFileCount : null,
            acceptsText ? request.MinTextLength : null, acceptsText ? request.MaxTextLength : null, open, close));
    }

    internal string Fingerprint() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Format = "assignment:v1", Text.Title, Text.ContentMarkdown, Mode = Mode.ToString(), MaxFileSizeKb,
        MaxFileCount, MinTextLength, MaxTextLength, AllowedExtensions, OpenDate, CloseDate
    })));

    private static Result<AssignmentCreation> Invalid(string field, string message) =>
        Result.Failure<AssignmentCreation>($"assignment.invalid_{field}", message);

    private static bool TryUtc(string? input, out DateTime? value)
    {
        value = null;
        if (input is null)
            return true;
        if (!TimestampPattern().IsMatch(input) || !DateTimeOffset.TryParse(input, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed))
            return false;
        value = parsed.UtcDateTime;
        return true;
    }

    [GeneratedRegex(@"\A\.[a-zA-Z0-9][a-zA-Z0-9_+-]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionPattern();

    // PostgreSQL timestamps have microsecond precision.
    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,6})?(?:Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampPattern();
}
