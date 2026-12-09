using System.Security.Cryptography;
using System.Text.Json;

namespace Backend.Api.Core.Common;

public sealed record ModuleMetadata(string Title, string? Description)
{
    internal static Result<ModuleMetadata> Normalize(string? title, string? description)
    {
        title = title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > CourseMetadata.MaxTitleLength || title.Contains('\0'))
            return Result.Failure<ModuleMetadata>("module.invalid_title", "Enter a title from 1 to 200 characters.");
        if (description is not null && (description.Length > CourseMetadata.MaxDescriptionLength || description.Contains('\0')))
            return Result.Failure<ModuleMetadata>("module.invalid_description", "Enter a description of up to 10,000 characters.");

        return Result.Success(new ModuleMetadata(title, description is "" ? null : description));
    }

    internal string CreationFingerprint()
    {
        // A fixed JSON array preserves the boundary between the two original fields.
        var input = JsonSerializer.SerializeToUtf8Bytes(new[] { Title, Description });
        return Convert.ToHexString(SHA256.HashData(input));
    }
}
