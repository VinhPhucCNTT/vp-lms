using Backend.Api.Core.Authorization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Api.Services.Content;
using Backend.Api.Services.Courses;
using Backend.Persistence.Entities.Assessments;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Sqids;

namespace Backend.Api.Endpoints.Assessment;

public static class AssessmentEndpoints
{
    public static void AddAssessmentEndpoints(this IEndpointRouteBuilder route)
    {
        var assessment = route.MapGroup("/api/assessments").RequireAuthorization();

        assessment.MapGet(
            "/",
            HandleQuery).RequireAuthorization("IsStudent");

        assessment.MapGet(
            "{activityId}",
            HandleGetById).RequireAuthorization("IsStudent");

        assessment.MapPost(
            "{activityId}/start",
            HandleStart).RequireAuthorization("IsStudent").AddEndpointFilter(ValidateAntiforgeryAsync)
            .RequireRateLimiting(AssessmentPassword.RateLimitPolicy);

        assessment.MapGet(
            "{activityId}/attempt/{attemptId}",
            HandleGetAttempt).RequireAuthorization("IsStudent");

        assessment.MapPost(
            "{activityId}/attempt/{attemptId}/question/{attemptQuestionId}/answer",
            HandleSaveAnswer).RequireAuthorization("IsStudent").AddEndpointFilter(ValidateAntiforgeryAsync);

        assessment.MapPost(
            "{activityId}/attempt/{attemptId}/question/{attemptQuestionId}/flag",
            HandleSetFlag).RequireAuthorization("IsStudent").AddEndpointFilter(ValidateAntiforgeryAsync);

        assessment.MapPost(
            "{activityId}/attempt/{attemptId}/submit",
            HandleSubmit).RequireAuthorization("IsStudent").AddEndpointFilter(ValidateAntiforgeryAsync);

        assessment.MapPost("{moduleId}", HandleCreate);

        assessment.MapPut("{activityId}", HandleUpdate);

        assessment.MapPost("{activityId}/set-publish", HandleSetPublish);

        assessment.MapGet("{activityId}/password", HandleGetPassword)
            .RequireAuthorization("IsInstructor");
        assessment.MapPost("{activityId}/password", HandleSetPassword)
            .RequireAuthorization("IsInstructor").AddEndpointFilter(ValidateAntiforgeryAsync)
            .RequireRateLimiting(AssessmentPassword.RateLimitPolicy);

        // assessment.MapPost("{activityId}/set-answer", HandleSetAnswer);

        // assessment.MapPost("{activityId}/grade/{answerId}", HandleGrade);
        // assessment.MapPut("{activityId}/build/add-question", HandleAddQuestion);
        // assessment.MapPut("{activityId}/build/add-question", HandleAddQuestion);

        // assessment.MapGet("{activityId}/time", HandleGetTime);
        // assessment.MapGet("{activityId}/restore", HandleRestore);
        // assessment.MapGet("{activityId}/attempt/{attemptId}", HandleGetAttempt);
    }

    private static async Task<Ok<List<AssessmentListResponse>>> HandleQuery(
        IAssessmentService assessmentService,
        CancellationToken ct)
    {
        return TypedResults.Ok(await assessmentService.QueryAsync(ct));
    }

    private static async ValueTask<object?> ValidateAntiforgeryAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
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

    private static async Task<IResult> HandleStart(string activityId, SqidsEncoder<long> sqidsEncoder,
        [FromBody] StartAssessmentRequest? request, IAssessmentAttemptService attemptService, CancellationToken ct)
    {
        var activity = sqidsEncoder.Decode(activityId);
        if (activity.Count != 1)
            return TypedResults.BadRequest();

        long? previousAttemptId = null;
        if (request?.PreviousAttemptSqid is { } previousSqid)
        {
            var previous = sqidsEncoder.Decode(previousSqid);
            if (previous.Count != 1)
                return TypedResults.BadRequest(new Error("assessment.invalid_attempt", "The previous attempt identifier is invalid."));
            previousAttemptId = previous[0];
        }

        var result = await attemptService.StartAsync(activity[0], request?.Password, previousAttemptId, ct);
        if (!result.IsSuccess)
            return AttemptError(result.Error!);

        var attempt = result.Value!;
        return TypedResults.Ok(new AssessmentAttemptResponse(sqidsEncoder.Encode(attempt.Id), attempt.StartedAt,
            attempt.SubmittedAt, attempt.ExpiresAt, DateTime.UtcNow, attempt.AttemptNumber, attempt.Status.ToString()));
    }

    private static async Task<IResult> HandleGetAttempt(string activityId, string attemptId,
        SqidsEncoder<long> sqidsEncoder, IAssessmentAttemptService attemptService, CancellationToken ct)
    {
        var activity = sqidsEncoder.Decode(activityId);
        var attempt = sqidsEncoder.Decode(attemptId);
        if (activity.Count != 1 || attempt.Count != 1)
            return TypedResults.BadRequest();

        var result = await attemptService.GetAsync(activity[0], attempt[0], ct);
        return result.IsSuccess ? TypedResults.Ok(ToDetailResponse(result.Value!, sqidsEncoder)) : AttemptError(result.Error!);
    }

    private static async Task<IResult> HandleSaveAnswer(string activityId, string attemptId, string attemptQuestionId,
        SaveAttemptAnswerRequest request, SqidsEncoder<long> sqidsEncoder,
        IAssessmentAttemptService attemptService, CancellationToken ct)
    {
        var activity = sqidsEncoder.Decode(activityId);
        var attempt = sqidsEncoder.Decode(attemptId);
        var question = sqidsEncoder.Decode(attemptQuestionId);
        if (activity.Count != 1 || attempt.Count != 1 || question.Count != 1)
            return TypedResults.BadRequest();

        var result = await attemptService.SaveAnswerAsync(activity[0], attempt[0], question[0],
            request.AnswerData, request.ExpectedAnsweredAt, ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : AttemptError(result.Error!);
    }

    private static async Task<IResult> HandleSubmit(string activityId, string attemptId,
        SqidsEncoder<long> sqidsEncoder, IAssessmentAttemptService attemptService, CancellationToken ct)
    {
        var activity = sqidsEncoder.Decode(activityId);
        var attempt = sqidsEncoder.Decode(attemptId);
        if (activity.Count != 1 || attempt.Count != 1)
            return TypedResults.BadRequest();

        var result = await attemptService.SubmitAsync(activity[0], attempt[0], ct);
        return result.IsSuccess ? TypedResults.Ok(ToDetailResponse(result.Value!, sqidsEncoder)) : AttemptError(result.Error!);
    }

    private static async Task<IResult> HandleSetFlag(string activityId, string attemptId, string attemptQuestionId,
        SetAttemptQuestionFlagRequest request, SqidsEncoder<long> sqidsEncoder,
        IAssessmentAttemptService attemptService, CancellationToken ct)
    {
        var activity = sqidsEncoder.Decode(activityId);
        var attempt = sqidsEncoder.Decode(attemptId);
        var question = sqidsEncoder.Decode(attemptQuestionId);
        if (activity.Count != 1 || attempt.Count != 1 || question.Count != 1)
            return TypedResults.BadRequest();
        if (request.IsFlagged is not { } isFlagged)
            return TypedResults.BadRequest(new Error("flag.invalid", "Supply a Boolean isFlagged value."));

        var result = await attemptService.SetFlagAsync(activity[0], attempt[0], question[0], isFlagged, ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : AttemptError(result.Error!);
    }

    private static IResult AttemptError(Error error) => error.Code switch
    {
        "notfound" => TypedResults.NotFound(error.Message),
        "answer.conflict" or "assessment.attempt_changed" => TypedResults.Conflict(error),
        _ => TypedResults.BadRequest(error)
    };

    private static AssessmentAttemptDetailResponse ToDetailResponse(AssessmentAttempt attempt, SqidsEncoder<long> sqids)
    {
        var active = attempt.Status == AssessmentAttemptStatus.InProgress;
        var questions = active ? attempt.Questions.OrderBy(q => q.OrderIndex).Select(q =>
        {
            var content = ParticipationQuestion.Read(q.AssessmentQuestion.QuestionType, q.AssessmentQuestion.QuestionData)!;
            return new AssessmentAttemptQuestionResponse(sqids.Encode(q.Id), q.AssessmentQuestion.QuestionType.ToString(),
                q.AssessmentQuestion.Text, content.PublicData(), q.OrderIndex, q.Points,
                content.ReadAnswer(q.Answer?.AnswerData), q.Answer?.AnsweredAt, q.IsFlagged);
        }).ToArray() : [];

        var result = !active && attempt.Assessment.ShowResults && attempt.TotalScore is not null
            ? AssessmentAggregateResult.From(attempt)
            : null;
        return new AssessmentAttemptDetailResponse(sqids.Encode(attempt.Id), attempt.StartedAt, attempt.SubmittedAt,
            attempt.ExpiresAt, DateTime.UtcNow, attempt.AttemptNumber, attempt.Status.ToString(), questions, result);
    }

    private static async
        Task<Results<Ok<AssessmentResponse>, BadRequest, NotFound<string>>>
        HandleGetById(
            string activityId,
            SqidsEncoder<long> sqidsEncoder,
            IAssessmentService assessmentService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(activityId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var result = await assessmentService.GetDtoByIdAsync(decoded[0], ct);
        return result is not null
            ? TypedResults.Ok(result)
            : TypedResults.NotFound("Assessment not found.");
    }

    private static async
        Task<Results<Ok<AssessmentResponse>, BadRequest, NotFound<string>>>
        HandleCreate(
            string moduleId,
            AssessmentRequest request,
            SqidsEncoder<long> sqidsEncoder,
            ICourseService courseService,
            ICourseAuthorization auth,
            IAssessmentService assessmentService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(moduleId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var course = await courseService.GetFromModuleAsync(decoded[0], ct);
        if (course is null || !await auth.IsCourseOwnerAsync(course))
            return TypedResults.NotFound("Course not found.");

        var result = await assessmentService.CreateAsync(decoded[0], request, ct);
        return TypedResults.Ok(result);
    }

    private static async
        Task<Results<Ok<AssessmentResponse>, BadRequest, NotFound<string>>>
        HandleUpdate(
            string activityId,
            AssessmentRequest request,
            SqidsEncoder<long> sqidsEncoder,
            ICourseService courseService,
            ICourseAuthorization auth,
            IAssessmentService assessmentService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(activityId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var course = await courseService.GetFromModuleAsync(decoded[0], ct);
        if (course is null || !await auth.IsCourseOwnerAsync(course))
            return TypedResults.NotFound("Course not found.");

        var result = await assessmentService.UpdateAsync(decoded[0], request, ct);
        return result is not null
            ? TypedResults.Ok(result)
            : TypedResults.NotFound("Assessment not found.");
    }


    private static async
        Task<Results<Ok<bool>, BadRequest, NotFound<string>>>
        HandleSetPublish(
            string activityId,
            SqidsEncoder<long> sqidsEncoder,
            ICourseService courseService,
            ICourseAuthorization auth,
            IAssessmentService assessmentService,
            CancellationToken ct,
            [AsParameters] bool isPublished = true)
    {
        var decoded = sqidsEncoder.Decode(activityId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var course = await courseService.GetFromModuleAsync(decoded[0], ct);
        if (course is null || !await auth.IsCourseOwnerAsync(course))
            return TypedResults.NotFound("Course not found.");

        var result = await assessmentService.SetPublishStatusAsync(decoded[0], isPublished, ct);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : TypedResults.NotFound(result.Error!.Message);
    }

    private static async
        Task<IResult>
        HandleGetPassword(
            string activityId,
            SqidsEncoder<long> sqidsEncoder,
            IAssessmentService assessmentService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(activityId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var result = await assessmentService.GetPasswordStatusAsync(decoded[0], ct);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : TypedResults.NotFound(result.Error!.Message);
    }

    private static async
        Task<IResult>
        HandleSetPassword(
            string activityId,
            [FromBody] string password,
            SqidsEncoder<long> sqidsEncoder,
            IAssessmentService assessmentService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(activityId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var result = await assessmentService.SetPasswordAsync(decoded[0], password, ct);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : TypedResults.NotFound(result.Error!.Message);
    }
}
