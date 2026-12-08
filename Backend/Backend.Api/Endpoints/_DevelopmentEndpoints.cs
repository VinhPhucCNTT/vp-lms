using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Users;
using Microsoft.AspNetCore.Http.HttpResults;
using Sqids;

namespace Backend.Api.Endpoints;

public static class DevelopmentOnlyEndpoints
{
    public static void AddDevEndpoints(this IEndpointRouteBuilder route)
    {
        var dev = route.MapGroup("/api/dev").WithTags("Development");

        dev.MapGet("users", HandleGetUsers);
        dev.MapGet("current-date-utc", () => TypedResults.Ok(DateTime.UtcNow));
        dev.MapGet("decode-sqid/{sqid}", HandleDecodeSqid);
    }

    private static async Task<Ok<PaginatedResponse<UserResponse>>> HandleGetUsers(
        [AsParameters] UserQueryRequest query, IUserService userService)
    {
        var results = await userService.QueryUsersAsync(query);
        return TypedResults.Ok(results);
    }

    private static async Task<IResult> HandleDecodeSqid(
        string sqid,
        SqidsEncoder<long> sqidsEncoder)
    {
        var decoded = sqidsEncoder.Decode(sqid);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        return TypedResults.Ok(decoded);
    }
}
