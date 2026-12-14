using System.Globalization;
using Backend.Persistence.Entities.Content;

namespace Backend.Api.Core.Common;

internal static class LessonAttachmentPolicy
{
    internal const int MaxCount = 5;
    internal const int MaxFileBytes = 10 * 1024 * 1024;
    internal const int MaxRequestBytes = MaxFileBytes + 64 * 1024;
    internal const string DownloadType = "application/octet-stream";
    internal static readonly Error InvalidSize = new("lesson.attachment_size", "Choose a nonempty file up to 10 MiB.");

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".txt", ".md", ".xlsx", ".csv", ".pptx", ".png", ".jpg", ".jpeg", ".py", ".c", ".cpp", ".h", ".hpp"
    };

    internal static Error? Validate(string name, long length)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 200 ||
            char.IsWhiteSpace(name[0]) || char.IsWhiteSpace(name[^1]) || name[0] == '.' || name[^1] == '.' ||
            name.IndexOfAny(['/', '\\', '<', '>', ':', '"', '|', '?', '*']) >= 0 ||
            name.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.Format) ||
            IsReservedName(name.Split('.')[0].TrimEnd()))
            return new("lesson.attachment_filename", "Choose a safe filename of at most 200 characters.");

        if (!Extensions.Contains(Path.GetExtension(name)))
            return new("lesson.attachment_extension", "This file extension is not allowed for lesson attachments.");
        return length is <= 0 or > MaxFileBytes ? InvalidSize : null;
    }

    private static bool IsReservedName(string stem)
    {
        stem = stem.ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                "123456789¹²³".Contains(stem[3]));
    }

    internal static bool SameUpload(FileAsset saved, FileAsset staged) =>
        saved.OriginalFileName == staged.OriginalFileName && saved.SizeInBytes == staged.SizeInBytes &&
        saved.Sha256Hash is not null && saved.Sha256Hash == staged.Sha256Hash;
}
