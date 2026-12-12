using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Auth;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Backend.Api.Endpoints;

public static class AuthEndpoints
{
    public static void AddAuthEndpoints(this IEndpointRouteBuilder route)
    {
        var auth = route.MapGroup("/api/auth").WithTags("Authentication");

        auth.MapGet("/", HandleGet).WithDescription("Authentication check.").RequireAuthorization();
        auth.MapPost("login", HandleLogin).WithDescription("Login.");
    }

    private static async
        Task<IResult>
        HandleGet() => TypedResults.Ok();

    private static async
        Task<Results<Ok<LoginResponse>, BadRequest<Error>>>
        HandleLogin(LoginRequest dto, IAuthenticationService authService, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.Email) || string.IsNullOrEmpty(dto.Password))
            return TypedResults.BadRequest(new Error("auth.required_fields", "Email and password are required."));

        var response = await authService.LoginAsync(dto, ct);
        if (response is null)
            return TypedResults.BadRequest(new Error("auth.invalid_credentials", "Invalid email or password."));

        return TypedResults.Ok(response);
    }
}
