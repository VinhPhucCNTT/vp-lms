using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Submissions;
using Backend.Persistence.Entities.Users;
using Microsoft.AspNetCore.Antiforgery;
using Sqids;

namespace Backend.Api.Endpoints;

public static class JudgeSubmissionEndpoints
{
    public static void AddJudgeSubmissionEndpoints(this IEndpointRouteBuilder route)
    {
        var group = route.MapGroup("/api/coding-submissions").WithTags("Coding Submissions")
            .RequireAuthorization(policy => policy.RequireRole(nameof(UserRoles.Student)));

        group.MapPost("/{activityId}", HandleSubmit).AddEndpointFilter(ValidateAntiforgeryAsync);
        group.MapGet("/{submissionId}", HandleGet);
        group.MapGet("/{activityId}/{submissionId}", HandleGet);
    }

    private static async Task<IResult> HandleSubmit(string activityId, ProblemSubmissionRequest request,
        SqidsEncoder<long> sqids, IProblemSubmissionService service, CancellationToken ct)
    {
        var activity = sqids.Decode(activityId);
        if (activity.Count != 1)
            return TypedResults.BadRequest();

        var profile = request.ProfileId is { Length: > 0 } value ? sqids.Decode(value) : [];
        if (profile.Count != 1)
            return TypedResults.BadRequest(new Error("judge.invalid_profile", "Select an available compiler profile for this problem."));

        var error = await service.ValidateSubmitAsync(activity[0], profile[0], request.SourceCode, ct);
        return error.Code switch
        {
            ProblemSubmissionService.NotFoundCode => TypedResults.NotFound(error),
            ProblemSubmissionService.UnavailableCode => TypedResults.Json(error, statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => TypedResults.BadRequest(error)
        };
    }

    private static async Task<IResult> HandleGet(string? activityId, string submissionId, HttpContext http, SqidsEncoder<long> sqids,
        IProblemSubmissionService service, CancellationToken ct)
    {
        var submission = sqids.Decode(submissionId);
        if (submission.Count != 1)
            return TypedResults.BadRequest();

        long? expectedActivityId = null;
        if (activityId is not null)
        {
            var activity = sqids.Decode(activityId);
            if (activity.Count != 1)
                return TypedResults.BadRequest();

            expectedActivityId = activity[0];
        }

        var response = await service.GetAsync(expectedActivityId, submission[0], ct);
        if (response is null)
            return TypedResults.NotFound();

        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Ok(response);
    }

    private static async ValueTask<object?> ValidateAntiforgeryAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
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
}
