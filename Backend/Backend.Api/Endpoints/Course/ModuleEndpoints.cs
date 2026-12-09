using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Courses;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Sqids;

namespace Backend.Api.Endpoints.Course;

public static class ModuleEndpoints
{
    public static void AddModuleEndpoints(this IEndpointRouteBuilder route)
    {
        var module = route.MapGroup("/api/module").WithTags("Modules");

        module.MapGet("{moduleId}/activities", HandleGetActivities).RequireAuthorization();
        module.MapGet("instructor/{moduleId}/activities", LessonEndpoints.HandleGetOwnedActivities)
            .RequireAuthorization("IsInstructor");
        module.MapGet("instructor/{moduleId}/lesson-creations/{operationId}", LessonEndpoints.HandleGetCreation)
            .RequireAuthorization("IsInstructor");

        module.MapPut("{moduleId}", HandleUpdate)
            .RequireAuthorization("IsInstructor").AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
        module.MapPost("publish/{moduleId}", (string moduleId, SqidsEncoder<long> sqids, IModuleService service, CancellationToken ct) =>
            SetPublication(moduleId, true, sqids, service, ct))
            .RequireAuthorization("IsInstructor").AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
        module.MapPost("unpublish/{moduleId}", (string moduleId, SqidsEncoder<long> sqids, IModuleService service, CancellationToken ct) =>
            SetPublication(moduleId, false, sqids, service, ct))
            .RequireAuthorization("IsInstructor").AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
    }

    private static async
        Task<Results<Ok<PaginatedResponse<ActivityResponse>>, BadRequest, NotFound>>
        HandleGetActivities(
            string moduleId,
            string? pageNumber,
            string? pageSize,
            SqidsEncoder<long> sqidsEncoder,
            IActivityService activityService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(moduleId);
        if (decoded.Count != 1 || !PageRequest.TryCreate(pageNumber, pageSize, out var page))
            return TypedResults.BadRequest();

        var result = await activityService.GetPublishedActivitiesAsync(decoded[0], page, ct);
        return result is not null ? TypedResults.Ok(result) : TypedResults.NotFound();
    }

    internal static async Task<IResult> HandleGetOwnedModules(string courseId, string? pageNumber, string? pageSize,
        Guid? creationOperationId, SqidsEncoder<long> sqids, IModuleService service, HttpContext context, CancellationToken ct)
    {
        var decoded = sqids.Decode(courseId);
        if (decoded.Count != 1 || !PageRequest.TryCreate(pageNumber, pageSize, out var page) || creationOperationId == Guid.Empty)
            return TypedResults.BadRequest();

        context.Response.Headers.CacheControl = "private, no-store";
        var result = await service.GetOwnedModulesAsync(decoded[0], page, creationOperationId, ct);
        return result is null ? TypedResults.NotFound() : TypedResults.Ok(result);
    }

    internal static async Task<IResult> HandleCreate(string courseId, [FromBody] ModuleCreateRequest request,
        SqidsEncoder<long> sqids, IModuleService service, CancellationToken ct)
    {
        var decoded = sqids.Decode(courseId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();
        if (request.CreationOperationId is not { } operationId || operationId == Guid.Empty)
            return TypedResults.BadRequest(new Error("module.invalid_creation_operation", "Supply a non-empty creation operation UUID."));
        var metadata = ModuleMetadata.Normalize(request.Title, request.Description);
        if (metadata.Value is null)
            return TypedResults.BadRequest(metadata.Error);

        var result = await service.CreateOwnedModuleAsync(decoded[0], metadata.Value, operationId, ct);
        if (result.Value is { } saved)
            return TypedResults.Ok(saved);
        return result.Error?.Code == "notfound" ? TypedResults.NotFound() : TypedResults.Conflict(result.Error);
    }

    private static async Task<IResult> HandleUpdate(string moduleId, [FromBody] ModuleMetadataRequest request,
        SqidsEncoder<long> sqids, IModuleService service, CancellationToken ct)
    {
        var decoded = sqids.Decode(moduleId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();
        var metadata = ModuleMetadata.Normalize(request.Title, request.Description);
        if (metadata.Value is null)
            return TypedResults.BadRequest(metadata.Error);

        var result = await service.UpdateOwnedModuleAsync(decoded[0], metadata.Value, ct);
        return result is null ? TypedResults.NotFound() : TypedResults.Ok(result);
    }

    private static async Task<IResult> SetPublication(string moduleId, bool isPublished,
        SqidsEncoder<long> sqids, IModuleService service, CancellationToken ct)
    {
        var decoded = sqids.Decode(moduleId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var result = await service.SetOwnedModulePublicationAsync(decoded[0], isPublished, ct);
        return result is null ? TypedResults.NotFound() : TypedResults.Ok(result);
    }

    private static async
        Task<Results<Ok, NotFound, BadRequest, UnauthorizedHttpResult>>
        HandleDelete(
            string moduleId,
            SqidsEncoder<long> sqidsEncoder,
            IModuleService moduleService)
    {
        var decoded = sqidsEncoder.Decode(moduleId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        return await moduleService.DeleteModuleAsync(decoded[0])
            ? TypedResults.Ok()
            : TypedResults.NotFound();
    }

    private static async
        Task<Results<Ok, NotFound, BadRequest, UnauthorizedHttpResult>>
        HandleReorder(
            string moduleId,
            [FromQuery] int orderIndex,
            SqidsEncoder<long> sqidsEncoder,
            IModuleService moduleService)
    {
        var decoded = sqidsEncoder.Decode(moduleId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        return await moduleService.ReorderModuleAsync(decoded[0], orderIndex)
            ? TypedResults.Ok()
            : TypedResults.NotFound();
    }
}
