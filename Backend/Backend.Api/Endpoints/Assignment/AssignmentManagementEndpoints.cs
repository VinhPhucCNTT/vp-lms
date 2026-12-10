using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Content;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using Sqids;

namespace Backend.Api.Endpoints.Assignment;

public static class AssignmentManagementEndpoints
{
    public static void AddAssignmentManagementEndpoints(this IEndpointRouteBuilder routes)
    {
        var modules = routes.MapGroup("/api/module/instructor/{moduleId}").RequireAuthorization("IsInstructor");
        modules.MapPost("assignments", Create).WithAssignmentMutation();
        modules.MapGet("assignment-creations/{operationId}", Recover);

        var assignments = routes.MapGroup("/api/assignment/instructor/{activityId}").RequireAuthorization("IsInstructor");
        assignments.MapGet("", Get);
        assignments.MapPut("", Edit).WithAssignmentMutation();
        assignments.MapPost("set-publish", SetPublication).WithAssignmentMutation();
    }

    private static async Task<IResult> Create(string moduleId, AssignmentCreateRequest request, SqidsEncoder<long> sqids,
        IAssignmentManagementService service, IOptions<KestrelServerOptions> kestrel, IOptions<FormOptions> form,
        CancellationToken ct)
    {
        var ids = sqids.Decode(moduleId);
        if (ids.Count != 1)
            return TypedResults.BadRequest();
        if (request.CreationOperationId is not { } operationId || operationId == Guid.Empty)
            return TypedResults.BadRequest(new Error("assignment.invalid_creation_operation", "Supply a non-empty creation operation UUID."));

        // Reserve space for JSON syntax or multipart headers. Use the existing upload unit conservatively.
        const long defaultRequestLimit = 30_000_000;
        var bodyLimit = Math.Min(defaultRequestLimit, kestrel.Value.Limits.MaxRequestBodySize ?? defaultRequestLimit);
        var maxFileKb = (int)(Math.Max(0, Math.Min(bodyLimit, form.Value.MultipartBodyLengthLimit) - 65_536) / 1024);
        var maxText = (int)(Math.Max(0, bodyLimit - 1024) / 6);
        var validated = AssignmentCreation.Normalize(request, maxFileKb, maxText);
        if (validated.Value is not { } input)
            return TypedResults.BadRequest(validated.Error);

        var result = await service.CreateAsync(ids[0], operationId, input, ct);
        if (result.Value is { } saved)
            return TypedResults.Ok(saved);
        return Failure(result.Error!);
    }

    private static async Task<IResult> Recover(string moduleId, string operationId, SqidsEncoder<long> sqids,
        IAssignmentManagementService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var ids = sqids.Decode(moduleId);
        if (ids.Count != 1 || !Guid.TryParse(operationId, out var operation) || operation == Guid.Empty)
            return TypedResults.BadRequest();

        var result = await service.RecoverAsync(ids[0], operation, ct);
        return result.IsSuccess ? TypedResults.Ok(new AssignmentCreationRecoveryResponse(result.Value)) : Failure(result.Error!);
    }

    private static async Task<IResult> Get(string activityId, SqidsEncoder<long> sqids,
        IAssignmentManagementService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var ids = sqids.Decode(activityId);
        if (ids.Count != 1)
            return TypedResults.BadRequest();

        return Managed(await service.GetAsync(ids[0], ct));
    }

    private static async Task<IResult> Edit(string activityId, AssignmentEditRequest request, SqidsEncoder<long> sqids,
        IAssignmentManagementService service, CancellationToken ct)
    {
        var ids = sqids.Decode(activityId);
        if (ids.Count != 1)
            return TypedResults.BadRequest();
        var text = AssignmentCreation.NormalizeText(request.Title, request.ContentMarkdown);
        if (text.Value is not { } input)
            return TypedResults.BadRequest(text.Error);

        return Managed(await service.UpdateAsync(ids[0], input, ct));
    }

    private static async Task<IResult> SetPublication(string activityId, AssignmentPublicationRequest request,
        SqidsEncoder<long> sqids, IAssignmentManagementService service, CancellationToken ct)
    {
        var ids = sqids.Decode(activityId);
        if (ids.Count != 1)
            return TypedResults.BadRequest();
        if (request.IsPublished is not { } published)
            return TypedResults.BadRequest(new Error("assignment.invalid_publication", "Supply an explicit publication state."));

        return Managed(await service.SetPublicationAsync(ids[0], published, ct));
    }

    private static IResult Failure(Error error) =>
        error.Code == "notfound" ? TypedResults.NotFound() : TypedResults.Conflict(error);

    private static IResult Managed(ManagedAssignmentResponse? saved) =>
        saved is null ? TypedResults.NotFound() : TypedResults.Ok(saved);

    private static RouteHandlerBuilder WithAssignmentMutation(this RouteHandlerBuilder route) => route
        .WithMetadata(new RequestSizeLimitAttribute(LessonText.MaxRequestBytes))
        .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
}
