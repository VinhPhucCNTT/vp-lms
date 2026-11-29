using Backend.Api.Core.Authorization;
using Backend.Api.Core.Types;
using Backend.Api.Services.Content;
using Backend.Api.Services.Courses;
using Microsoft.AspNetCore.Http.HttpResults;
using Sqids;

namespace Backend.Api.Endpoints;

public static class LessonEndpoints
{
    public static void AddLessonEndpoints(this IEndpointRouteBuilder route)
    {
        var lesson = route.MapGroup("/api/lesson");

        lesson.MapGet("{activityId}", HandleGetById).RequireAuthorization();
        lesson.MapPost("{moduleId}", HandleCreate).RequireAuthorization();
        lesson.MapPut("{activityId}", HandleUpdate).RequireAuthorization();

        lesson.MapPost("{activityId}/set-publish", HandleSetPublish);
    }

    private static async
        Task<Results<Ok<LessonResponse>, BadRequest, NotFound>>
        HandleGetById(
            string activityId,
            SqidsEncoder<long> sqidsEncoder,
            ILessonService lessonService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(activityId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var result = await lessonService.GetLessonByIdAsync(decoded[0], ct);
        return result is not null
            ? TypedResults.Ok(result)
            : TypedResults.NotFound();
    }

    private static async
        Task<Results<Ok<LessonResponse>, BadRequest, NotFound<string>>>
        HandleCreate(
            string moduleId,
            LessonRequest request,
            SqidsEncoder<long> sqidsEncoder,
            ICourseService courseService,
            ICourseAuthorization auth,
            ILessonService lessonService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(moduleId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var course = await courseService.GetFromModuleAsync(decoded[0]);
        if (course is null || !await auth.IsCourseOwnerAsync(course))
            return TypedResults.NotFound("Course not found.");

        var result = await lessonService.CreateAsync(decoded[0], request, ct);
        return TypedResults.Ok(result);
    }

    private static async
        Task<Results<Ok<LessonResponse>, BadRequest, NotFound>>
        HandleUpdate(
            string activityId,
            LessonRequest request,
            SqidsEncoder<long> sqidsEncoder,
            ICourseService courseService,
            ICourseAuthorization auth,
            ILessonService lessonService)
    {
        var decoded = sqidsEncoder.Decode(activityId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var course = await courseService.GetFromModuleAsync(decoded[0]);
        if (course is null || !await auth.IsCourseOwnerAsync(course))
            return TypedResults.NotFound();

        var result = await lessonService.UpdateLessonAsync(decoded[0], request);
        return result is not null
            ? TypedResults.Ok(result)
            : TypedResults.NotFound();
    }

    private static async
        Task<Results<Ok<bool>, BadRequest, NotFound<string>>>
        HandleSetPublish(
            string activityId,
            SqidsEncoder<long> sqidsEncoder,
            ICourseService courseService,
            ICourseAuthorization auth,
            ILessonService lessonService,
            CancellationToken ct,
            [AsParameters] bool isPublished = true)
    {
        var decoded = sqidsEncoder.Decode(activityId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var course = await courseService.GetFromModuleAsync(decoded[0]);
        if (course is null || !await auth.IsCourseOwnerAsync(course))
            return TypedResults.NotFound("Course not found.");

        var result = await lessonService.SetPublishStatusAsync(decoded[0], isPublished, ct);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : TypedResults.NotFound(result.Error!.Message);
    }
}

