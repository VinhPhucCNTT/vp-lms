using Backend.Api.Core.Common;
using Backend.Api.Services.Content;
using Microsoft.AspNetCore.Mvc;
using Sqids;

namespace Backend.Api.Endpoints;

internal static class LessonAttachmentEndpoints
{
    internal static void AddLessonAttachmentEndpoints(this RouteGroupBuilder lesson)
    {
        var manage = lesson.MapGroup("instructor/{activityId}/attachments").RequireAuthorization("IsInstructor");
        manage.MapGet("", List);
        manage.MapGet("uploads/{operationId}", Recover);
        manage.MapPut("uploads/{operationId}", Upload)
            .WithMetadata(new RequestSizeLimitAttribute(LessonAttachmentPolicy.MaxRequestBytes),
                new RequestFormLimitsAttribute
                {
                    MultipartBodyLengthLimit = LessonAttachmentPolicy.MaxRequestBytes,
                    ValueCountLimit = 2,
                    ValueLengthLimit = 1024
                })
            .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
        manage.MapDelete("{fileId}", Remove).AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
        lesson.MapGet("{activityId}/attachments/{fileId}", Download).RequireAuthorization();
    }

    private static async Task<IResult> List(string activityId, SqidsEncoder<long> sqids, ILessonAttachmentService service,
        HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var activity = sqids.Decode(activityId);
        if (activity.Count != 1)
            return TypedResults.BadRequest();
        var attachments = await service.ListAsync(activity[0], ct);
        return attachments is null ? TypedResults.NotFound() : TypedResults.Ok(attachments);
    }

    private static async Task<IResult> Recover(string activityId, string operationId, SqidsEncoder<long> sqids,
        ILessonAttachmentService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var activity = sqids.Decode(activityId);
        if (activity.Count != 1 || !Guid.TryParse(operationId, out var operation) || operation == Guid.Empty)
            return TypedResults.BadRequest();
        var result = await service.RecoverAsync(activity[0], operation, ct);
        return result is null ? TypedResults.NotFound() : TypedResults.Ok(result);
    }

    private static async Task<IResult> Upload(string activityId, string operationId, IFormFile? file,
        SqidsEncoder<long> sqids, ILessonAttachmentService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var activity = sqids.Decode(activityId);
        if (activity.Count != 1 || !Guid.TryParse(operationId, out var operation) || operation == Guid.Empty)
            return TypedResults.BadRequest(new Error("lesson.attachment_identity", "Supply a lesson and a nonempty upload UUID."));
        if (file is null || context.Request.Form.Files.Count != 1)
            return TypedResults.BadRequest(new Error("lesson.attachment_count", "Upload exactly one file."));

        var result = await service.UploadAsync(activity[0], operation, file, ct);
        if (result.IsSuccess)
            return TypedResults.Ok(result.Value);
        return result.Error!.Code switch
        {
            "notfound" => TypedResults.NotFound(),
            "lesson.attachment_operation_conflict" or "lesson.attachment_limit" => TypedResults.Conflict(result.Error),
            "lesson.attachment_filename" or "lesson.attachment_extension" or "lesson.attachment_size" =>
                TypedResults.BadRequest(result.Error),
            _ => TypedResults.InternalServerError(new Error("lesson.attachment_save_failed",
                "The attachment upload could not be confirmed. Check the saved upload before retrying."))
        };
    }

    private static async Task<IResult> Remove(string activityId, string fileId, SqidsEncoder<long> sqids,
        ILessonAttachmentService service, CancellationToken ct)
    {
        var activity = sqids.Decode(activityId);
        var file = sqids.Decode(fileId);
        if (activity.Count != 1 || file.Count != 1)
            return TypedResults.BadRequest();
        return await service.RemoveAsync(activity[0], file[0], ct) ? TypedResults.NoContent() : TypedResults.NotFound();
    }

    private static async Task<IResult> Download(string activityId, string fileId, SqidsEncoder<long> sqids,
        ILessonAttachmentService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        var activity = sqids.Decode(activityId);
        var file = sqids.Decode(fileId);
        if (activity.Count != 1 || file.Count != 1)
            return TypedResults.BadRequest();
        return await service.DownloadAsync(activity[0], file[0], ct) ?? TypedResults.NotFound();
    }
}
