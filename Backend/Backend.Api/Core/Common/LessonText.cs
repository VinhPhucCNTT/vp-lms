using System.Security.Cryptography;
using System.Text.Json;

namespace Backend.Api.Core.Common;

public sealed record LessonText(string Title, string ContentMarkdown)
{
    internal const int MaxMarkdownLength = 100_000;
    // A JSON escape can take six bytes per UTF-16 code unit.
    internal const int MaxRequestBytes = 640 * 1024;

    internal static Result<LessonText> Normalize(string? title, string? contentMarkdown)
    {
        title = title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > CourseMetadata.MaxTitleLength || title.Contains('\0'))
            return Result.Failure<LessonText>("lesson.invalid_title", "Enter a title from 1 to 200 characters.");

        if (contentMarkdown is null || contentMarkdown.Length > MaxMarkdownLength || contentMarkdown.Contains('\0'))
            return Result.Failure<LessonText>("lesson.invalid_markdown", "Supply Markdown of up to 100,000 UTF-16 code units without null characters.");

        return Result.Success(new LessonText(title, contentMarkdown));
    }

    internal string CreationFingerprint() =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { Title, ContentMarkdown })));
}
