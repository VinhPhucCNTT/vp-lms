using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Courses;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sqids;

namespace Backend.Api.Endpoints.Course;

public static class CourseEndpoints
{
    public static void AddCourseEndpoints(this IEndpointRouteBuilder route)
    {
        var course = route.MapGroup("/api/course").WithTags("Courses").RequireAuthorization();

        course.MapGet("{courseId}", HandleGetCourseById).WithDescription("Get by Id.");
        course.MapGet("student", HandleGetStudent).WithDescription("Get current student courses.");
        course.MapGet("instructor", HandleGetInstructor).RequireAuthorization("IsInstructor");
        course.MapGet("instructor/{courseId}", HandleGetOwnedCourse).RequireAuthorization("IsInstructor");
        course.MapGet("explore", HandleGetExplore).WithDescription("Get explore page info.");
        course.MapGet("", HandleQuery).WithDescription("Query for courses.");
        course.MapGet("recent", HandleGetRecent).WithDescription("Get recently accessed courses.");

        course.MapGet("{courseId}/modules", HandleGetModules);
        course.MapGet("instructor/{courseId}/modules", ModuleEndpoints.HandleGetOwnedModules)
            .RequireAuthorization("IsInstructor");
        course.MapPost("{courseId}/modules", ModuleEndpoints.HandleCreate)
            .RequireAuthorization("IsInstructor").AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);

        course.MapPost("", HandleCreate).RequireAuthorization("IsInstructor").WithCourseFormLimits()
            .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
        course.MapPatch("{courseId}", HandleUpdate).RequireAuthorization("IsInstructor").WithCourseFormLimits()
            .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);

        course.MapPost("{courseId}/publish", (string courseId, SqidsEncoder<long> sqids, ICourseService service, CancellationToken ct) =>
            SetPublication(courseId, true, sqids, service, ct))
            .RequireAuthorization("IsInstructor").AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
        course.MapPost("{courseId}/unpublish", (string courseId, SqidsEncoder<long> sqids, ICourseService service, CancellationToken ct) =>
            SetPublication(courseId, false, sqids, service, ct))
            .RequireAuthorization("IsInstructor").AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
    }

    private static async
        Task<Results<Ok<CourseDetailResponse>, BadRequest, NotFound>>
        HandleGetCourseById(
            string courseId,
            SqidsEncoder<long> sqidsEncoder,
            ICourseService courseService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(courseId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var result = await courseService.GetDtoAsync(decoded[0], ct);
        return result is not null
            ? TypedResults.Ok(result)
            : TypedResults.NotFound();
    }

    private static async
        Task<Ok<PaginatedResponse<StudentCourseResponse>>>
        HandleGetStudent(
            [AsParameters] PageRequest page,
            ICourseService courseService,
            CancellationToken ct)
        => TypedResults.Ok(
            await courseService.GetStudentCoursesAsync(page, ct));

    private static async Task<IResult> HandleGetInstructor(
        string? pageNumber, string? pageSize, string? isPublished, string? title,
        ICourseService courseService, CancellationToken ct)
    {
        if (!PageRequest.TryCreate(pageNumber, pageSize, out var page) ||
            title?.Length > CourseMetadata.MaxTitleLength || title?.Contains('\0') == true)
            return TypedResults.BadRequest();

        bool? publication = null;
        if (isPublished is not null)
        {
            if (!bool.TryParse(isPublished, out var parsed))
                return TypedResults.BadRequest();
            publication = parsed;
        }

        return TypedResults.Ok(await courseService.GetInstructorCoursesAsync(page, publication, title?.Trim(), ct));
    }

    private static async Task<IResult> HandleGetOwnedCourse(
        string courseId, SqidsEncoder<long> sqids, ICourseService service, HttpContext context, CancellationToken ct)
    {
        var decoded = sqids.Decode(courseId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        context.Response.Headers.CacheControl = "private, no-store";
        var course = await service.GetOwnedCourseAsync(decoded[0], ct);
        return course is null ? TypedResults.NotFound() : TypedResults.Ok(course);
    }

    private static async
        Task<Ok<ExploreCourseResponse>>
        HandleGetExplore(ICourseService courseService,
            CancellationToken ct) => TypedResults.Ok(
            await courseService.GetExploreAsync(ct));

    private static async
        Task<Ok<PaginatedResponse<CourseDetailResponse>>>
        HandleQuery([AsParameters] CourseQueryRequest query, ICourseService courseService,
            CancellationToken ct) => TypedResults.Ok(
            await courseService.QueryCoursesAsync(query, ct));

    private static async
        Task<Results<Ok<PaginatedResponse<ModuleResponse>>, BadRequest, NotFound>>
        HandleGetModules(
            string courseId,
            string? pageNumber,
            string? pageSize,
            SqidsEncoder<long> sqidsEncoder,
            IModuleService moduleService,
            CancellationToken ct)
    {
        var decoded = sqidsEncoder.Decode(courseId);
        if (decoded.Count != 1 || !PageRequest.TryCreate(pageNumber, pageSize, out var page))
            return TypedResults.BadRequest();

        var result = await moduleService.GetCourseModulesAsync(decoded[0], page, ct);
        return result is not null ? TypedResults.Ok(result) : TypedResults.NotFound();
    }

    private static async Task<IResult> HandleCreate(
        [FromForm] CourseForm? form, HttpContext context, SqidsEncoder<long> sqids, ICourseService service, CancellationToken ct)
    {
        if (context.Request.Form.Files.Count > 0)
            return TypedResults.BadRequest(UnsupportedImage);

        var title = form?.Title?.Trim() ?? "";
        var error = CourseMetadata.Validate(title, form?.Description);
        if (error is not null)
            return TypedResults.BadRequest(error);

        if (!CourseDepartmentField.TryRead(context.Request.Form, sqids, out var department))
            return TypedResults.BadRequest(DepartmentMetadata.InvalidId);

        try
        {
            return TypedResults.Ok(await service.CreateCourseAsync(title, form?.Description, department.Id, ct));
        }
        catch (DbUpdateException ex) when (IsDuplicateTitle(ex))
        {
            return TypedResults.Conflict(DuplicateTitle);
        }
        catch (DbUpdateException ex) when (DepartmentMetadata.IsConstraintViolation(ex, PostgresErrorCodes.ForeignKeyViolation,
            DepartmentMetadata.CourseForeignKey))
        {
            return TypedResults.Conflict(DepartmentMetadata.StaleSelection);
        }
    }

    private static async Task<IResult> HandleUpdate(
        string courseId, [FromForm] CourseForm? form, HttpContext context,
        SqidsEncoder<long> sqids, ICourseService service, CancellationToken ct)
    {
        var decoded = sqids.Decode(courseId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        if (context.Request.Form.Files.Count > 0)
            return TypedResults.BadRequest(UnsupportedImage);

        var title = context.Request.Form.ContainsKey("title") ? form?.Title?.Trim() ?? "" : null;
        var description = context.Request.Form.ContainsKey("description") ? form?.Description ?? "" : null;
        var error = CourseMetadata.Validate(title, description);
        if (error is not null)
            return TypedResults.BadRequest(error);
        if (!CourseDepartmentField.TryRead(context.Request.Form, sqids, out var department))
            return await service.GetOwnedCourseAsync(decoded[0], ct) is null
                ? TypedResults.NotFound() : TypedResults.BadRequest(DepartmentMetadata.InvalidId);

        var patch = new CoursePatchRequest(title, description, form?.EnrollmentOpen, department);
        if (CourseMetadata.ValidatePatchFields(patch) is { } patchError)
            return TypedResults.BadRequest(patchError);

        try
        {
            var course = await service.UpdateCourseAsync(decoded[0], patch, ct);
            return course is null ? TypedResults.NotFound() : TypedResults.Ok(course);
        }
        catch (DbUpdateException ex) when (IsDuplicateTitle(ex))
        {
            return TypedResults.Conflict(DuplicateTitle);
        }
        catch (DbUpdateException ex) when (DepartmentMetadata.IsConstraintViolation(ex, PostgresErrorCodes.ForeignKeyViolation,
            DepartmentMetadata.CourseForeignKey))
        {
            return TypedResults.Conflict(DepartmentMetadata.StaleSelection);
        }
    }

    private static async Task<IResult> SetPublication(
        string courseId, bool published, SqidsEncoder<long> sqids, ICourseService service, CancellationToken ct)
    {
        var decoded = sqids.Decode(courseId);
        if (decoded.Count != 1)
            return TypedResults.BadRequest();

        var course = await service.SetCoursePublishStatusAsync(decoded[0], published, ct);
        return course is null ? TypedResults.NotFound() : TypedResults.Ok(course);
    }

    private static RouteHandlerBuilder WithCourseFormLimits(this RouteHandlerBuilder route)
    {
        const int bodyLimit = 64 * 1024;
        return route.WithMetadata(new RequestSizeLimitAttribute(bodyLimit),
            new RequestFormLimitsAttribute { MultipartBodyLengthLimit = bodyLimit, ValueLengthLimit = bodyLimit });
    }

    private static readonly Error UnsupportedImage = new("course.image_deferred", "Course image uploads are unavailable.");
    private static readonly Error DuplicateTitle = new("course.duplicate_title", "You already have a course with this title.");

    private static bool IsDuplicateTitle(DbUpdateException ex) => ex.InnerException is PostgresException
    {
        SqlState: PostgresErrorCodes.UniqueViolation,
        ConstraintName: "ix_courses_instructor_id_title"
    };

    private static async
        Task<IResult>
        HandleGetRecent(
            ICourseService courseService,
            CancellationToken ct,
            [AsParameters] int count = 10)
    {
        var result = await courseService.GetRecentAsync(count, ct);
        return TypedResults.Ok(result);
    }
}
