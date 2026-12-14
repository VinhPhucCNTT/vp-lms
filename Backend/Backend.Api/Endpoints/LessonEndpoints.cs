using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Content;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Sqids;

namespace Backend.Api.Endpoints;

public static class LessonEndpoints
{
    public static void AddLessonEndpoints(this IEndpointRouteBuilder route)
    {
        var lesson = route.MapGroup("/api/lesson");

        lesson.MapGet("{activityId}", HandleGetById).RequireAuthorization();
        lesson.MapGet("instructor/{activityId}", HandleGetOwned).RequireAuthorization("IsInstructor");
        lesson.MapPost("{moduleId}", HandleCreate).WithLessonMutation();
        lesson.MapPut("{activityId}", HandleUpdate).WithLessonMutation();
        lesson.MapPost("{activityId}/set-publish", HandleSetPublish).WithLessonMutation();
        lesson.AddLessonAttachmentEndpoints();
    }

    private static async Task<Results<Ok<LessonResponse>, BadRequest, NotFound>> HandleGetById(
        string activityId, SqidsEncoder<long> sqidsEncoder, ILessonService lessonService, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var decoded = sqidsEncoder.Decode(activityId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var result = await lessonService.GetLessonByIdAsync(decoded[0], ct);
        return result is not null ? TypedResults.Ok(result) : TypedResults.NotFound();
    }

    internal static async Task<IResult> HandleGetOwnedActivities(string moduleId, string? pageNumber, string? pageSize,
        SqidsEncoder<long> sqids, ILessonService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var ids = sqids.Decode(moduleId);
        if (ids.Count != 1 || !PageRequest.TryCreate(pageNumber, pageSize, out var page))
            return TypedResults.BadRequest();

        var result = await service.GetOwnedActivitiesAsync(ids[0], page, ct);
        return result is null ? TypedResults.NotFound() : TypedResults.Ok(result);
    }

    private static async Task<IResult> HandleGetOwned(string activityId, SqidsEncoder<long> sqids,
        ILessonService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var ids = sqids.Decode(activityId);
        if (ids.Count != 1)
            return TypedResults.BadRequest();

        var saved = await service.GetOwnedLessonAsync(ids[0], ct);
        return saved is null ? TypedResults.NotFound() : TypedResults.Ok(saved);
    }

    internal static async Task<IResult> HandleGetCreation(string moduleId, string operationId, SqidsEncoder<long> sqids,
        ILessonService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var ids = sqids.Decode(moduleId);
        if (ids.Count != 1 || !Guid.TryParse(operationId, out var operation) || operation == Guid.Empty)
            return TypedResults.BadRequest();

        var result = await service.GetOwnedCreationAsync(ids[0], operation, ct);
        if (result.IsSuccess)
            return TypedResults.Ok(new LessonCreationRecoveryResponse(result.Value));
        return result.Error?.Code == "notfound" ? TypedResults.NotFound() : TypedResults.Conflict(result.Error);
    }

    private static async Task<IResult> HandleCreate(string moduleId, LessonCreateRequest request, SqidsEncoder<long> sqids,
        ILessonService service, CancellationToken ct)
    {
        var ids = sqids.Decode(moduleId);
        if (ids.Count != 1)
            return TypedResults.BadRequest();
        if (request.CreationOperationId is not { } operation || operation == Guid.Empty)
            return TypedResults.BadRequest(new Error("lesson.invalid_creation_operation", "Supply a non-empty creation operation UUID."));
        var text = LessonText.Normalize(request.Title, request.ContentMarkdown);
        if (text.Value is null)
            return TypedResults.BadRequest(text.Error);

        var result = await service.CreateOwnedLessonAsync(ids[0], text.Value, operation, ct);
        if (result.Value is { } saved)
            return TypedResults.Ok(saved);
        return result.Error?.Code == "notfound" ? TypedResults.NotFound() : TypedResults.Conflict(result.Error);
    }

    private static async Task<IResult> HandleUpdate(string activityId, LessonEditRequest request, SqidsEncoder<long> sqids,
        ILessonService service, CancellationToken ct)
    {
        var ids = sqids.Decode(activityId);
        if (ids.Count != 1)
            return TypedResults.BadRequest();
        var text = LessonText.Normalize(request.Title, request.ContentMarkdown);
        if (text.Value is null)
            return TypedResults.BadRequest(text.Error);

        var saved = await service.UpdateOwnedLessonAsync(ids[0], text.Value, ct);
        return saved is null ? TypedResults.NotFound() : TypedResults.Ok(saved);
    }

    private static async Task<IResult> HandleSetPublish(string activityId, LessonPublicationRequest request, SqidsEncoder<long> sqids,
        ILessonService service, CancellationToken ct)
    {
        var ids = sqids.Decode(activityId);
        if (ids.Count != 1)
            return TypedResults.BadRequest();
        if (request.IsPublished is not { } published)
            return TypedResults.BadRequest(new Error("lesson.invalid_publication", "Supply an explicit publication state."));

        var saved = await service.SetOwnedPublicationAsync(ids[0], published, ct);
        return saved is null ? TypedResults.NotFound() : TypedResults.Ok(saved);
    }

    private static RouteHandlerBuilder WithLessonMutation(this RouteHandlerBuilder route) => route
        .RequireAuthorization("IsInstructor")
        .WithMetadata(new RequestSizeLimitAttribute(LessonText.MaxRequestBytes))
        .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
}
