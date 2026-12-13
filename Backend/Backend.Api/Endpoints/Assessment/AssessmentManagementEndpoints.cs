using System.Buffers;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Content;
using Microsoft.AspNetCore.Mvc;
using Sqids;

namespace Backend.Api.Endpoints.Assessment;

public static class AssessmentManagementEndpoints
{
    private static readonly Error InvalidJson = new("assessment.invalid_request", "Supply a valid assessment settings request.");
    private static readonly Error InvalidPublicationJson = new("assessment.invalid_publication_request",
        "Supply a desired publication state and the current assessment revision.");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web) { AllowDuplicateProperties = false };

    public static void AddAssessmentManagementEndpoints(this IEndpointRouteBuilder routes)
    {
        var modules = routes.MapGroup("/api/module/instructor/{moduleId}").RequireAuthorization("IsInstructor");
        modules.MapPost("assessments", Create).WithAssessmentMutation();
        modules.MapGet("assessment-creations/{operationId}", Recover);

        var assessments = routes.MapGroup("/api/assessment/instructor/{activityId}").RequireAuthorization("IsInstructor");
        assessments.MapGet("", Get);
        assessments.MapPut("", Edit).WithAssessmentMutation();
        assessments.MapPost("set-publish", SetPublication).WithAssessmentMutation();
    }

    private static async Task<IResult> Create(string moduleId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(moduleId) is not [> 0 and var id])
            return TypedResults.BadRequest();

        var (input, error) = await ReadBodyAsync<AssessmentCreateRequest>(request, LessonText.MaxRequestBytes, InvalidJson, Json, ct);
        if (input is null)
            return error!;
        if (input.CreationOperationId is not { } operation || operation == Guid.Empty)
            return TypedResults.BadRequest(new Error("assessment.invalid_creation_operation", "Supply a non-empty creation operation UUID."));

        var validated = AssessmentSettings.Normalize(input);
        if (validated.Value is not { } settings)
            return TypedResults.BadRequest(validated.Error);

        return Managed(await service.CreateAsync(id, operation, settings, ct));
    }

    private static async Task<IResult> Recover(string moduleId, string operationId, SqidsEncoder<long> sqids,
        IAssessmentManagementService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (sqids.Decode(moduleId) is not [> 0 and var id] || !Guid.TryParse(operationId, out var operation) || operation == Guid.Empty)
            return TypedResults.BadRequest();

        var result = await service.RecoverAsync(id, operation, ct);
        return result.IsSuccess ? TypedResults.Ok(new AssessmentCreationRecoveryResponse(result.Value)) : Failure(result.Error!);
    }

    private static async Task<IResult> Get(string activityId, SqidsEncoder<long> sqids,
        IAssessmentManagementService service, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (sqids.Decode(activityId) is not [> 0 and var id])
            return TypedResults.BadRequest();
        var saved = await service.GetAsync(id, ct);
        return saved is null ? TypedResults.NotFound() : TypedResults.Ok(saved);
    }

    private static async Task<IResult> Edit(string activityId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(activityId) is not [> 0 and var id])
            return TypedResults.BadRequest();
        var (input, error) = await ReadBodyAsync<AssessmentSettingsUpdateRequest>(request, LessonText.MaxRequestBytes, InvalidJson, Json, ct);
        return input is null ? error! : Managed(await service.UpdateAsync(id, input, ct));
    }

    private static async Task<IResult> SetPublication(string activityId, HttpRequest request, SqidsEncoder<long> sqids,
        IAssessmentManagementService service, CancellationToken ct)
    {
        if (sqids.Decode(activityId) is not [> 0 and var id])
            return TypedResults.BadRequest();
        var (input, error) = await ReadBodyAsync<AssessmentPublicationRequest>(
            request, LessonText.MaxRequestBytes, InvalidPublicationJson, Json, ct);
        if (input is null)
            return error!;
        if (input.IsPublished is not { } published)
            return TypedResults.BadRequest(InvalidPublicationJson);
        return Managed(await service.SetPublicationAsync(id, published, input.ExpectedRevision, ct));
    }

    internal static async Task<(T? Input, IResult? Error)> ReadBodyAsync<T>(HttpRequest request, int limit,
        Error invalidJson, JsonSerializerOptions json, CancellationToken ct) where T : class
    {
        if (request.ContentLength > limit)
            return (null, TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge));
        if (!request.HasJsonContentType())
            return (null, TypedResults.BadRequest(invalidJson));

        // Bound streamed requests as well as requests that declare Content-Length.
        var buffer = ArrayPool<byte>.Shared.Rent(limit + 1);
        try
        {
            var length = await request.Body.ReadAtLeastAsync(buffer.AsMemory(0, limit + 1), limit + 1, false, ct);
            if (length > limit)
                return (null, TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge));
            var input = JsonSerializer.Deserialize<T>(buffer.AsSpan(0, length), json);
            return input is null ? (null, TypedResults.BadRequest(invalidJson)) : (input, null);
        }
        catch (JsonException)
        {
            return (null, TypedResults.BadRequest(invalidJson));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (null, TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static IResult Failure(Error error) => error.Code switch
    {
        "notfound" => TypedResults.NotFound(),
        "assessment.settings_stale" or "assessment.publication_stale"
            => TypedResults.Json(error, statusCode: StatusCodes.Status412PreconditionFailed),
        "assessment.settings_revision_required" or "assessment.publication_revision_required"
            => TypedResults.Json(error, statusCode: StatusCodes.Status428PreconditionRequired),
        "assessment.settings_revision_exhausted" or "assessment.publication_revision_exhausted" => TypedResults.Conflict(error),
        "assessment.creation_operation_reserved" or "assessment.creation_operation_conflict" or "assessment.order_exhausted"
            => TypedResults.Conflict(error),
        _ => TypedResults.BadRequest(error)
    };

    private static IResult Managed(Result<ManagedAssessmentResponse> result) =>
        result.Value is { } saved ? TypedResults.Ok(saved) : Failure(result.Error!);

    private static RouteHandlerBuilder WithAssessmentMutation(this RouteHandlerBuilder route) => route
        .WithMetadata(new RequestSizeLimitAttribute(LessonText.MaxRequestBytes))
        .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
}
