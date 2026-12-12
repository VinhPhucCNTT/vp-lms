using Backend.Persistence.Entities.Users;

namespace Backend.Api.Core.Types;

public record UserResponse(
    string Id,
    UserRoles Role,
    string Email,
    string FirstName,
    string LastName,
    string? AvatarFileId,
    DateTime CreatedAt) : IEntityResponse;

public record UserQueryRequest(
    int PageNumber,
    int PageSize,
    string? Email,
    string? FirstName,
    string? LastName,
    UserRoles? Role
);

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
