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
        questions.MapPost("copy", Copy).WithQuestionMutation();
        var groups = questions.MapGroup("groups");
        groups.MapPost("", CreateGroup).WithQuestionMutation();
        groups.MapPut("{groupId}", EditGroup).WithQuestionMutation();
        groups.MapDelete("{groupId}", RemoveGroup).WithQuestionMutation();
        groups.MapPost("reorder", ReorderGroup).WithQuestionMutation();
        groups.MapPut("membership", SetMembership).WithQuestionMutation();
        groups.MapPost("ungroup", Ungroup).WithQuestionMutation();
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

    private static async Task<IResult> Copy(string activityId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(activityId) is not [> 0 and var id])
            return TypedResults.BadRequest();
        var (input, error) = await ReadBody<AssessmentQuestionCopyRequest>(request, ct);
        if (input is null)
            return error!;
        if (input.BankId is null || sqids.Decode(input.BankId) is not [> 0 and var bankId] ||
            !TryOptionalId(sqids, input.GroupId, out var groupId) ||
            !TryIds(sqids, input.QuestionIds, AssessmentQuestionManagementService.MaxCopyQuestions, out var questionIds))
            return TypedResults.BadRequest(InvalidJson);

        return Reply(await service.CopyAsync(id, Revision(request), bankId, questionIds, input.Points, groupId, ct));
    }

    private static Task<IResult> CreateGroup(string activityId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct) =>
        WriteGroup(activityId, null, request, sqids, service, ct);

    private static Task<IResult> EditGroup(string activityId, string groupId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct) =>
        WriteGroup(activityId, groupId, request, sqids, service, ct);

    private static async Task<IResult> WriteGroup(string activityId, string? groupId, HttpRequest request,
        SqidsEncoder<long> sqids, IAssessmentQuestionManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(activityId) is not [> 0 and var id] || !TryOptionalId(sqids, groupId, out var group))
            return TypedResults.BadRequest(InvalidJson);
        var (input, error) = await ReadBody<AssessmentGroupWriteRequest>(request, ct);
        return input is null ? error! : Reply(await service.WriteGroupAsync(id, Revision(request), group, input, ct));
    }

    private static async Task<IResult> RemoveGroup(string activityId, string groupId, HttpRequest request,
        SqidsEncoder<long> sqids, IAssessmentQuestionManagementService service, CancellationToken ct) =>
        sqids.Decode(activityId) is [> 0 and var id] && sqids.Decode(groupId) is [> 0 and var group]
            ? Reply(await service.RemoveGroupAsync(id, Revision(request), group, ct))
            : TypedResults.BadRequest(InvalidJson);

    private static async Task<IResult> ReorderGroup(string activityId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(activityId) is not [> 0 and var id])
            return TypedResults.BadRequest();
        var (input, error) = await ReadBody<AssessmentGroupReorderRequest>(request, ct);
        if (input is null)
            return error!;
        if (input.GroupId is null || sqids.Decode(input.GroupId) is not [> 0 and var group] ||
            input.NeighborId is null || sqids.Decode(input.NeighborId) is not [> 0 and var neighbor])
            return TypedResults.BadRequest(InvalidJson);
        return Reply(await service.ReorderGroupsAsync(id, Revision(request), group, neighbor, ct));
    }

    private static async Task<IResult> SetMembership(string activityId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(activityId) is not [> 0 and var id])
            return TypedResults.BadRequest();
        var (input, error) = await ReadBody<AssessmentGroupMembershipRequest>(request, ct);
        if (input is null)
            return error!;
        if (!TryOptionalId(sqids, input.GroupId, out var group) ||
            !TryIds(sqids, input.QuestionIds, AssessmentQuestionAuthoring.MaxQuestions, out var questions))
            return TypedResults.BadRequest(InvalidJson);
        return Reply(await service.SetMembershipAsync(id, Revision(request), group, questions, ct));
    }

    private static async Task<IResult> Ungroup(string activityId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentQuestionManagementService service, CancellationToken ct) =>
        sqids.Decode(activityId) is [> 0 and var id]
            ? Reply(await service.UngroupAsync(id, Revision(request), ct))
            : TypedResults.BadRequest(InvalidJson);

    private static bool TryOptionalId(SqidsEncoder<long> sqids, string? input, out long? id)
    {
        id = null;
        if (input is null)
            return true;
        if (sqids.Decode(input) is not [> 0 and var decoded])
            return false;
        id = decoded;
        return true;
    }

    private static bool TryIds(SqidsEncoder<long> sqids, string?[]? input, int limit, out long[] ids)
    {
        ids = [];
        if (input is null || input.Length == 0 || input.Length > limit)
            return false;
        var decoded = new HashSet<long>();
        ids = new long[input.Length];
        for (var i = 0; i < input.Length; i++)
        {
            if (input[i] is not { } value || sqids.Decode(value) is not [> 0 and var id] || !decoded.Add(id))
                return false;
            ids[i] = id;
        }
        return true;
    }

    private static IResult Reply<T>(Result<T> result) where T : class
    {
        if (result.Value is { } saved)
            return TypedResults.Ok(saved);
        var error = result.Error!;
        return error.Code switch
        {
            "notfound" => TypedResults.NotFound(),
            "assessment_question.stale" => TypedResults.Json(error, statusCode: StatusCodes.Status412PreconditionFailed),
            "assessment_question.revision_required" => TypedResults.Json(error, statusCode: StatusCodes.Status428PreconditionRequired),
            "assessment_question.published" or "assessment_question.attempt_history" or
            "assessment_question.order_exhausted" or "assessment_question.revision_exhausted" or
            "assessment_question.already_copied" or "assessment_group.last_group" => TypedResults.Conflict(error),
            _ => TypedResults.BadRequest(error)
        };
    }

    private static RouteHandlerBuilder WithQuestionMutation(this RouteHandlerBuilder route) => route
        .WithMetadata(new RequestSizeLimitAttribute(AssessmentQuestionAuthoring.MaxRequestBytes))
        .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
}
