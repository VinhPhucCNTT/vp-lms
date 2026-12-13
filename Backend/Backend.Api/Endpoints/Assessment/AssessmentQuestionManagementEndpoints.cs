using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Microsoft.AspNetCore.Mvc;
using Sqids;

namespace Backend.Api.Endpoints.Assessment;

public static class AssessmentQuestionManagementEndpoints
{
    private const string RevisionHeader = "X-Assessment-Revision";
    private static readonly Error InvalidJson = new("assessment_question.invalid_request", "Supply a valid question request.");

    public static void AddAssessmentQuestionManagementEndpoints(this IEndpointRouteBuilder routes)
    {
        var questions = routes.MapGroup("/api/assessment/instructor/{activityId}/questions")
            .RequireAuthorization("IsInstructor");
        questions.MapGet("", Get);
        questions.MapPost("", Create).WithQuestionMutation();
        questions.MapPut("{questionId}", Edit).WithQuestionMutation();
        questions.MapDelete("{questionId}", Remove).WithQuestionMutation();
        questions.MapPost("reorder", Reorder).WithQuestionMutation();
    }

    private static async Task<IResult> Get(string activityId, HttpContext context, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (sqids.Decode(activityId) is not [> 0 and var id])
            return TypedResults.BadRequest();
        var saved = await service.GetAsync(id, ct);
        return saved is null ? TypedResults.NotFound() : TypedResults.Ok(saved);
    }

    private static Task<IResult> Create(string activityId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct) =>
        Write(activityId, null, request, sqids, service, ct);

    private static Task<IResult> Edit(string activityId, string questionId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct) =>
        Write(activityId, questionId, request, sqids, service, ct);

    private static async Task<IResult> Write(string activityId, string? questionId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(activityId) is not [> 0 and var id])
            return TypedResults.BadRequest();
        long? question = null;
        if (questionId is not null)
        {
            if (sqids.Decode(questionId) is not [> 0 and var decoded])
                return TypedResults.BadRequest();
            question = decoded;
        }
        var (input, error) = await ReadBody<AssessmentQuestionWriteRequest>(request, ct);
        return input is null ? error! : Reply(await service.WriteAsync(id, Revision(request), question, input, ct));
    }

    private static async Task<IResult> Remove(string activityId, string questionId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct) =>
        sqids.Decode(activityId) is [> 0 and var id] && sqids.Decode(questionId) is [> 0 and var question]
            ? Reply(await service.RemoveAsync(id, Revision(request), question, ct))
            : TypedResults.BadRequest();

    private static async Task<IResult> Reorder(string activityId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(activityId) is not [> 0 and var id])
            return TypedResults.BadRequest();
        var (input, error) = await ReadBody<AssessmentQuestionReorderRequest>(request, ct);
        if (input is null)
            return error!;
        if (input.QuestionId is null || sqids.Decode(input.QuestionId) is not [> 0 and var question] ||
            input.NeighborId is null || sqids.Decode(input.NeighborId) is not [> 0 and var neighbor])
            return TypedResults.BadRequest(InvalidJson);
        return Reply(await service.ReorderAsync(id, Revision(request), question, neighbor, ct));
    }

    private static string? Revision(HttpRequest request) =>
        request.Headers.TryGetValue(RevisionHeader, out var revision) ? revision.ToString() : null;

    private static Task<(T? Input, IResult? Error)> ReadBody<T>(HttpRequest request, CancellationToken ct) where T : class =>
        AssessmentManagementEndpoints.ReadBodyAsync<T>(request, AssessmentQuestionAuthoring.MaxRequestBytes,
            InvalidJson, AssessmentQuestionAuthoring.RequestJson, ct);

    private static IResult Reply(Result<AssessmentQuestionMutationResponse> result)
    {
        if (result.Value is { } saved)
            return TypedResults.Ok(saved);
        var error = result.Error!;
        return error.Code switch
        {
            "notfound" => TypedResults.NotFound(),
            "assessment_question.stale" => TypedResults.Json(error, statusCode: StatusCodes.Status412PreconditionFailed),
            "assessment_question.revision_required" => TypedResults.Json(error, statusCode: StatusCodes.Status428PreconditionRequired),
            "assessment_question.published" or "assessment_question.attempt_history" or "assessment_question.grouped" or
            "assessment_question.order_exhausted" or "assessment_question.revision_exhausted" => TypedResults.Conflict(error),
            _ => TypedResults.BadRequest(error)
        };
    }

    private static RouteHandlerBuilder WithQuestionMutation(this RouteHandlerBuilder route) => route
        .WithMetadata(new RequestSizeLimitAttribute(AssessmentQuestionAuthoring.MaxRequestBytes))
        .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
}
