using Backend.Api.Services.Content;
using Backend.Persistence.Entities.Users;
using Sqids;

namespace Backend.Api.Endpoints;

public static class CodingProblemEndpoints
{
    public static void AddCodingProblemEndpoints(this IEndpointRouteBuilder route)
    {
        var group = route.MapGroup("/api/coding-problems").WithTags("Coding Problems")
            .RequireAuthorization(policy => policy.RequireRole(nameof(UserRoles.Student)))
            .AddEndpointFilter((context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "private, no-store";
                return next(context);
            });

        group.MapGet("/{activityId}", async (string activityId, SqidsEncoder<long> sqids,
            ICodingProblemService service, CancellationToken ct) =>
        {
            var id = sqids.Decode(activityId);
            if (id.Count != 1)
                return (IResult)TypedResults.BadRequest();

            var problem = await service.GetAsync(id[0], ct);
            return problem is null ? TypedResults.NotFound() : TypedResults.Ok(problem);
        });

        group.MapGet("/{activityId}/test-cases", async (string activityId, SqidsEncoder<long> sqids,
            ICodingProblemService service, CancellationToken ct) =>
        {
            var id = sqids.Decode(activityId);
            if (id.Count != 1)
                return (IResult)TypedResults.BadRequest();

            var problem = await service.GetAsync(id[0], ct);
            return problem is null ? TypedResults.NotFound() : TypedResults.Ok(problem.Examples);
        });

        group.MapGet("/{activityId}/compiler-profile", async (string activityId, SqidsEncoder<long> sqids,
            ICodingProblemService service, CancellationToken ct) =>
        {
            var id = sqids.Decode(activityId);
            if (id.Count != 1)
                return (IResult)TypedResults.BadRequest();

            var problem = await service.GetAsync(id[0], ct);
            return problem is null ? TypedResults.NotFound() : TypedResults.Ok(problem.CompilerProfiles);
        });
    }
}
