using Backend.Api.Core.Common;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Backend.Api.Endpoints;

public static class AntiforgeryEndpoints
{
    public static void AddAntiforgeryEndpoints(this IEndpointRouteBuilder route)
    {
        route.MapGet("/api/antiforgery/token", HandleGetToken)
            .RequireAuthorization();
    }

    private static Ok<AntiforgeryTokenResponse> HandleGetToken(
        IAntiforgery antiforgery,
        HttpContext context)
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        return TypedResults.Ok(new AntiforgeryTokenResponse(tokens.RequestToken));
    }

    internal static async ValueTask<object?> ValidateMutationAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var antiforgery = http.RequestServices.GetRequiredService<IAntiforgery>();
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return TypedResults.BadRequest(new Error("antiforgery.invalid", "Antiforgery validation failed."));
        }

        return await next(context);
    }

    private sealed record AntiforgeryTokenResponse(string? Token);
}
