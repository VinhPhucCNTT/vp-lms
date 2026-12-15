using Backend.Api.Core.Types;

namespace Backend.Api.Core.Common;

internal static class CourseMetadata
{
    internal const int MaxTitleLength = 200;
    internal const int MaxDescriptionLength = 10_000;

    internal static Error? ValidatePatchFields(CoursePatchRequest patch)
    {
        var hasMetadata = patch.Title is not null || patch.Description is not null || patch.Department.Supplied;
        if (!hasMetadata && patch.EnrollmentOpen is null)
            return new Error("course.no_changes", "Supply at least one course field to update.");
        if (hasMetadata && patch.EnrollmentOpen is not null)
            return new Error("course.separate_enrollment", "Save enrollment availability separately from course details.");
        return null;
    }
    internal static Error? Validate(string? title, string? description)
    {
        if (title is not null && (title.Length == 0 || title.Length > MaxTitleLength || title.Contains('\0')))
            return new Error("course.invalid_title", "Enter a title from 1 to 200 characters.");
        if (description is not null && (description.Length > MaxDescriptionLength || description.Contains('\0')))
            return new Error("course.invalid_description", "Enter a description of up to 10,000 characters.");
        return null;
    }
}
