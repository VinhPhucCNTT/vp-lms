namespace Backend.Api.Core.Common;

internal static class CourseMetadata
{
    internal const int MaxTitleLength = 200;
    internal const int MaxDescriptionLength = 10_000;

    internal static Error? Validate(string? title, string? description)
    {
        if (title is not null && (title.Length == 0 || title.Length > MaxTitleLength || title.Contains('\0')))
            return new Error("course.invalid_title", "Enter a title from 1 to 200 characters.");
        if (description is not null && (description.Length > MaxDescriptionLength || description.Contains('\0')))
            return new Error("course.invalid_description", "Enter a description of up to 10,000 characters.");
        return null;
    }
}
