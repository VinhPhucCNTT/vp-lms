using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Endpoints.Assessment;
using Backend.Api.Services.Content;
using Microsoft.AspNetCore.Mvc;
using Sqids;

namespace Backend.Api.Endpoints;

public static class CodingProblemManagementEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static void AddCodingProblemManagementEndpoints(this IEndpointRouteBuilder routes)
    {
        var modules = routes.MapGroup("/api/module/instructor/{id}").RequireAuthorization("IsInstructor")
            .AddEndpointFilter(PrivateResponse);
        MapMutation<CodingDraftRequest>(modules, "coding-problems", "POST", (service, id, input, ct) => service.CreateAsync(id, input, ct));
        modules.MapGet("coding-problem-creations/{operationId}", Recover);

        var problems = routes.MapGroup("/api/coding-problems/instructor").RequireAuthorization("IsInstructor")
            .AddEndpointFilter(PrivateResponse);
        problems.MapGet("", List);
        problems.MapGet("{id}", Get);
        MapMutation<CodingDraftRequest>(problems, "{id}", "PUT", (service, id, input, ct) => service.EditAsync(id, input, ct));
        MapMutation<CodingAvailabilityRequest>(problems, "{id}/availability", "PUT", (service, id, input, ct) => service.SetAvailabilityAsync(id, input, ct));
        MapMutation<CodingCasesRequest>(problems, "{id}/test-cases", "PUT", (service, id, input, ct) => service.SaveCasesAsync(id, input, ct));
        MapMutation<CodingPublicationRequest>(problems, "{id}/set-publish", "POST", (service, id, input, ct) => service.SetPublicationAsync(id, input, ct));
    }

    private static ValueTask<object?> PrivateResponse(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "private, no-store";
        return next(context);
    }

    private static void MapMutation<T>(RouteGroupBuilder group, string path, string method,
        Func<CodingProblemManagementService, long, T, CancellationToken, Task<Result<ManagedCodingProblem>>> mutate) where T : class
    {
        group.MapMethods(path, [method], async (string id, HttpRequest request, SqidsEncoder<long> sqids,
            CodingProblemManagementService service, CancellationToken ct) =>
        {
            if (sqids.Decode(id) is not [> 0 and var key])
                return TypedResults.BadRequest();
            var (input, error) = await AssessmentManagementEndpoints.ReadBodyAsync<T>(request,
                CodingAuthoring.MaxRequestBytes, new("coding.invalid_request", "Supply a valid coding problem request."), Json, ct);
            if (input is null)
                return error!;
            var result = await mutate(service, key, input, ct);
            return result.IsSuccess ? (IResult)TypedResults.Ok(result.Value) : Failure(result.Error!);
        })
        .WithMetadata(new RequestSizeLimitAttribute(CodingAuthoring.MaxRequestBytes))
        .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
    }

    private static async Task<IResult> Recover(string id, string operationId, SqidsEncoder<long> sqids,
        CodingProblemManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(id) is not [> 0 and var key] || !Guid.TryParse(operationId, out var operation) || operation == Guid.Empty)
            return TypedResults.BadRequest();
        var result = await service.RecoverAsync(key, operation, ct);
        return result.IsSuccess ? TypedResults.Ok(new { problem = result.Value }) : Failure(result.Error!);
    }

    private static async Task<IResult> Get(string id, SqidsEncoder<long> sqids,
        CodingProblemManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(id) is not [> 0 and var key])
            return TypedResults.BadRequest();
        return await service.GetAsync(key, ct) is { } saved ? TypedResults.Ok(saved) : TypedResults.NotFound();
    }

    private static async Task<IResult> List(string? pageNumber, string? pageSize, CodingProblemManagementService service, CancellationToken ct) =>
        PageRequest.TryCreate(pageNumber, pageSize, out var page) ? TypedResults.Ok(await service.ListAsync(page, ct)) : TypedResults.BadRequest();

    private static IResult Failure(Error error) => error.Code switch
    {
        "notfound" => TypedResults.NotFound(),
        "coding.revision_required" => TypedResults.Json(error, statusCode: StatusCodes.Status428PreconditionRequired),
        "coding.stale" => TypedResults.Json(error, statusCode: StatusCodes.Status412PreconditionFailed),
        "coding.creation_reserved" or "coding.creation_conflict" or "coding.order_exhausted" or "coding.frozen" or
            "coding.revision_exhausted" or "coding.profile_conflict" => TypedResults.Conflict(error),
        _ => TypedResults.BadRequest(error)
    };
}
