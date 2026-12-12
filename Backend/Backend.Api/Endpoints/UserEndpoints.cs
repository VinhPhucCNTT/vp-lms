using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Persistence.Entities.Users;
using Backend.Api.Services.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Sqids;

namespace Backend.Api.Endpoints;

public static class UserEndpoints
{
    private const int CreateBodyLimit = 8 * 1024;
    private static readonly Error InvalidCreateJson = new("user.invalid_json", "Send a JSON account object.");

    public static void AddUserEndpoints(this IEndpointRouteBuilder route)
    {
        route.MapGet("/api/admin/users", HandleDirectory)
            .WithTags("Users")
            .RequireAuthorization("IsAdmin");

        var user = route.MapGroup("/api/user").WithTags("Users");

        user.MapGet("{id}", HandleGetById).RequireAuthorization();
        user.MapGet("{id}/stat", HandleGetUserStat).RequireAuthorization();

        user.MapPost("", HandleCreate)
            .RequireAuthorization("IsAdmin")
            .Produces<UserResponse>(StatusCodes.Status201Created)
            .WithMetadata(new RequestSizeLimitAttribute(CreateBodyLimit))
            .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);

        user.MapPatch("", HandleUpdateSelf).RequireAuthorization();

        user.MapGet("{id}/check", HandleCheckActive).RequireAuthorization();
    }

    private static async Task<Results<Ok<PaginatedResponse<UserDirectoryRow>>, BadRequest<Error>>> HandleDirectory(
        string? pageNumber, string? pageSize, string? search, string? role, string? isActive,
        HttpContext context, IUserService userService, CancellationToken ct)
    {
        if (!UserDirectoryRequest.TryCreate(pageNumber, pageSize, search, role, isActive, out var query))
            return TypedResults.BadRequest(new Error("user.invalid_directory_query", "Invalid directory search, filters or page."));

        context.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Ok(await userService.GetDirectoryAsync(query, ct));
    }

    private static async
        Task<Results<Ok<UserResponse>, BadRequest, NotFound>>
        HandleGetById(
            string id,
            SqidsEncoder<long> sqidsEncoder,
            [FromServices] IUserService userService,
            CurrentUserService caller)
    {
        var decoded = sqidsEncoder.Decode(id);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        if (!CanReadUser(caller, decoded[0]))
            return TypedResults.NotFound();

        var result = await userService.GetUserByIdAsync(decoded[0]);
        return result is not null
            ? TypedResults.Ok(result)
            : TypedResults.NotFound();
    }

    private static async
        Task<Results<Ok<UserStatResponse>, BadRequest, NotFound>>
        HandleGetUserStat(
            string id,
            SqidsEncoder<long> sqidsEncoder,
            [FromServices] IUserService userService,
            CurrentUserService caller)
    {
        var decoded = sqidsEncoder.Decode(id);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        if (!CanReadUser(caller, decoded[0]))
            return TypedResults.NotFound();

        var result = await userService.GetUserStatAsync(decoded[0]);
        return result is not null
            ? TypedResults.Ok(result)
            : TypedResults.NotFound();
    }

    private static async Task<IResult> HandleCreate(
        HttpRequest request, IUserService userService, CancellationToken ct)
    {
        if (request.ContentLength > CreateBodyLimit)
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        if (!request.HasJsonContentType())
            return TypedResults.BadRequest(InvalidCreateJson);

        UserCreateRequest? account;
        try
        {
            var body = new byte[CreateBodyLimit + 1];
            var length = await request.Body.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, ct);
            if (length > CreateBodyLimit)
                return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);

            account = JsonSerializer.Deserialize<UserCreateRequest>(body.AsSpan(0, length), JsonSerializerOptions.Web);
        }
        catch (BadHttpRequestException bodyError) when (bodyError.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        catch (JsonException)
        {
            return TypedResults.BadRequest(InvalidCreateJson);
        }
        if (account is null)
            return TypedResults.BadRequest(InvalidCreateJson);

        var result = await userService.CreateUserAsync(account, ct);
        if (result.IsSuccess)
            return TypedResults.Created($"/api/user/{result.Value!.Id}", result.Value);

        var error = result.Error!;
        return error.Code switch
        {
            "user.duplicate_email" => TypedResults.Conflict(error),
            "user.creation_unconfirmed" => TypedResults.Json(error, statusCode: StatusCodes.Status500InternalServerError),
            _ => TypedResults.BadRequest(error)
        };
    }

    private static async
        Task<IResult>
        HandleUpdateSelf(
            [FromForm] UserPatchRequest? request,
            [FromServices] IUserService userService,
            HttpContext context,
            IAntiforgery antiforgery,
            CancellationToken ct)
    {
        if (request is null)
            return TypedResults.BadRequest();

        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            return TypedResults.BadRequest("Antiforgery validation failed.");
        }

        var result = await userService.UpdateSelfAsync(request, ct);
        if (result.IsSuccess)
            return TypedResults.Ok(result.Value);
        return result.Error!.Code == "user.reserved_email"
            ? TypedResults.BadRequest(result.Error)
            : TypedResults.NotFound();
    }

    private static async
        Task<Results<Ok<bool>, BadRequest, NotFound>>
        HandleCheckActive(
            string id,
            SqidsEncoder<long> sqidsEncoder,
            [FromServices] IUserService userService,
            CurrentUserService caller)
    {
        var decoded = sqidsEncoder.Decode(id);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        if (!CanReadUser(caller, decoded[0]))
            return TypedResults.NotFound();

        var result = await userService.IsUserActiveAsync(decoded[0]);
        return TypedResults.Ok(result);
    }

    private static bool CanReadUser(CurrentUserService caller, long id) =>
        caller.UserId == id || caller.Principal?.IsInRole(nameof(UserRoles.Admin)) == true;
}
