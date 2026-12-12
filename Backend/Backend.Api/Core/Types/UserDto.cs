using Backend.Api.Core.Common;
using Backend.Persistence.Entities.Users;
using System.Diagnostics.CodeAnalysis;

namespace Backend.Api.Core.Types;

public record UserResponse(
    string Id,
    UserRoles Role,
    string Email,
    string FirstName,
    string LastName,
    string? AvatarFileId,
    DateTime CreatedAt) : IEntityResponse;

public sealed record UserDirectoryRequest(PageRequest Page, string? Search, UserRoles? Role, bool? IsActive)
{
    internal static bool TryCreate(string? pageNumber, string? pageSize, string? search, string? role,
        string? isActive, [NotNullWhen(true)] out UserDirectoryRequest? query)
    {
        query = null;
        if (!PageRequest.TryCreate(pageNumber, pageSize, out var page) ||
            search?.Length > 255 || search?.Any(char.IsControl) == true)
            return false;

        UserRoles? roleFilter = null;
        if (role is not null)
        {
            if (!Enum.TryParse<UserRoles>(role, ignoreCase: true, out var parsed) ||
                !Enum.IsDefined(parsed) || !role.Equals(parsed.ToString(), StringComparison.OrdinalIgnoreCase))
                return false;
            roleFilter = parsed;
        }

        bool? activeFilter = null;
        if (isActive is not null)
        {
            if (!bool.TryParse(isActive, out var parsed))
                return false;
            activeFilter = parsed;
        }

        var term = search?.Trim();
        query = new UserDirectoryRequest(page, string.IsNullOrEmpty(term) ? null : term, roleFilter, activeFilter);
        return true;
    }
}

public sealed record UserDirectoryRow(
    string Id,
    string FirstName,
    string LastName,
    string Email,
    string Role,
    bool IsActive,
    DateTime CreatedAt);

public record UserStatResponse(
    DateTime CreatedAt,
    int CourseCreated,
    int CourseEnrolled
// int CourseCompleted // TODO: Get completed courses
);

public record UserCreateRequest(
    string? Email,
    string? FirstName,
    string? LastName,
    string? Password,
    string? Role
);

public sealed record UserPatchRequest
{
    public string? Email { get; init; }
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
    public string? Password { get; init; }
    public IFormFile? AvatarFile { get; init; }
}
