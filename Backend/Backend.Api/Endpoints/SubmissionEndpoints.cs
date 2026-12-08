using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Content;
using Backend.Api.Services.Submissions;
using Microsoft.AspNetCore.Antiforgery;
using Sqids;

namespace Backend.Api.Endpoints;

public static class SubmissionEndpoints
{
    public static void AddSubmissionEndpoints(this IEndpointRouteBuilder route)
    {
        var submissions = route.MapGroup("/api/assignment-submission").RequireAuthorization("IsInstructor");

        submissions.MapGet("instructor", HandleGetInstructorAll);
        submissions.MapGet("pending/instructor", HandleGetInstructorUngraded);
        submissions.MapGet("{submissionId}", HandleGetById);
        submissions.MapGet("{submissionId}/files/{fileId}", HandleGetAttachment);
        var grading = submissions.MapGroup("{submissionId}/grade").AddEndpointFilter(ValidateAntiforgeryAsync);
        grading.MapPost("", HandleCreateGrade);
        grading.MapPut("", HandleCorrectGrade);

        // Reserve the retired literal so it cannot be interpreted as a submission ID.
        route.MapGet("/api/assignment-submission/student-self-grades", () => TypedResults.NotFound())
            .AllowAnonymous().ExcludeFromDescription();
    }

    private static async ValueTask<object?> ValidateAntiforgeryAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var antiforgery = context.HttpContext.RequestServices.GetRequiredService<IAntiforgery>();
        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return TypedResults.BadRequest(new Error("antiforgery.invalid", "Antiforgery validation failed."));
        }

        return await next(context);
    }

    private static Task<IResult> HandleCreateGrade(string submissionId, AssignmentGradeRequest request,
        SqidsEncoder<long> sqids, IAssignmentGradeService grades, HttpContext context, CancellationToken ct) =>
        SaveGradeAsync(submissionId, request, sqids, grades.GradeAsync, context, ct);

    private static Task<IResult> HandleCorrectGrade(string submissionId, AssignmentGradeRequest request,
        SqidsEncoder<long> sqids, IAssignmentGradeService grades, HttpContext context, CancellationToken ct) =>
        SaveGradeAsync(submissionId, request, sqids, grades.UpdateAsync, context, ct);

    private static async Task<IResult> SaveGradeAsync(string submissionId, AssignmentGradeRequest request,
        SqidsEncoder<long> sqids, Func<long, AssignmentGradeRequest, CancellationToken, Task<Result<AssignmentGradeResponse>>> save,
        HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var decoded = sqids.Decode(submissionId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest(new Error("grade.invalid_submission_id", "Invalid submission ID."));

        var result = await save(decoded[0], request, ct);
        if (result.IsSuccess)
            return TypedResults.Ok(result.Value);

        return result.Error!.Code switch
        {
            "notfound" => TypedResults.NotFound(result.Error),
            "conflict" => TypedResults.Conflict(result.Error),
            _ => TypedResults.BadRequest(result.Error)
        };
    }

    private static async Task<IResult> HandleGetInstructorAll(
        string? pageNumber,
        string? pageSize,
        string? status,
        ISubmissionService submissions,
        HttpContext context,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (!PageRequest.TryCreate(pageNumber, pageSize, out var page) ||
            status is not (null or "submitted" or "graded"))
            return TypedResults.BadRequest("Invalid paging or submission status.");

        return TypedResults.Ok(await submissions.GetInstructorAllAsync(page, status, ct));
    }

    private static async Task<IResult> HandleGetInstructorUngraded(
        string? count,
        ISubmissionService submissions,
        HttpContext context,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (!PageRequest.TryCreate(null, count, out var page))
            return TypedResults.BadRequest("Invalid pending submission count.");

        var result = await submissions.GetInstructorAllAsync(page, "submitted", ct);
        return TypedResults.Ok(result.Data);
    }

    private static async Task<IResult> HandleGetById(
        string submissionId,
        SqidsEncoder<long> sqids,
        ISubmissionService submissions,
        HttpContext context,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var decoded = sqids.Decode(submissionId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var detail = await submissions.GetInstructorDetailAsync(decoded[0], ct);
        return detail is null ? TypedResults.NotFound() : TypedResults.Ok(detail);
    }

    private static async Task<IResult> HandleGetAttachment(
        string submissionId,
        string fileId,
        SqidsEncoder<long> sqids,
        IFileService files,
        HttpContext context,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var submission = sqids.Decode(submissionId);
        var file = sqids.Decode(fileId);
        if (submission.Count != 1 || file.Count != 1)
            return TypedResults.BadRequest();

        return await files.GetInstructorAttachmentAsync(submission[0], file[0], ct) ?? TypedResults.NotFound();
    }
}
