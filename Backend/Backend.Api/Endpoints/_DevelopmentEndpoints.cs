using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Users;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Api.Endpoints;

public static class DevelopmentOnlyEndpoints
{
    public static void AddDevEndpoints(this IEndpointRouteBuilder route)
    {
        var dev = route.MapGroup("/api/dev").WithTags("Development");

        dev.MapGet("users", HandleGetUsers);
        dev.MapGet("current-date-utc", () => TypedResults.Ok(DateTime.UtcNow));
    }

    private static async Task<Ok<PaginatedResponse<UserResponse>>> HandleGetUsers(
        [AsParameters] UserQueryRequest query, IUserService userService)
    {
        var results = await userService.QueryUsersAsync(query);
        return TypedResults.Ok(results);
    }
}
