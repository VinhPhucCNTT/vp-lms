using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Data;
using Backend.Persistence.Data.Configurations;
using Backend.Persistence.Entities.Courses;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sqids;

namespace Backend.Api.Endpoints;

public static class DepartmentEndpoints
{
    private const int BodyLimit = 8 * 1024;
    private static readonly Error DuplicateName = new("department.duplicate_name", "A department already uses this name.");
    private static readonly Error InUse = new("department.in_use", "This department is still assigned to a course, which may be a retained course.");
    private static readonly Error InvalidJson = new("department.invalid_json", "Send a JSON object with a department name.");

    public static void AddDepartmentEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/departments", ListAsync).RequireAuthorization("IsInstructor").WithTags("Departments");
        var admin = routes.MapGroup("/api/admin/departments").RequireAuthorization("IsAdmin").WithTags("Departments");
        admin.MapPost("", (HttpRequest request, IDbContextFactory<AppDbContext> factory, SqidsEncoder<long> sqids, CancellationToken ct)
            => SaveAsync(null, request, factory, sqids, ct)).WithMetadata(new RequestSizeLimitAttribute(BodyLimit))
            .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
        admin.MapPatch("{id}", SaveAsync).WithMetadata(new RequestSizeLimitAttribute(BodyLimit))
            .AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
        admin.MapDelete("{id}", RemoveAsync).AddEndpointFilter(AntiforgeryEndpoints.ValidateMutationAsync);
    }

    private static async Task<IResult> ListAsync(HttpContext context, IDbContextFactory<AppDbContext> factory, SqidsEncoder<long> sqids, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.Departments.AsNoTracking().OrderBy(department => department.Name).ThenBy(department => department.Id)
            .Select(department => new { department.Id, department.Name }).ToListAsync(ct);
        return TypedResults.Ok(rows.ConvertAll(row => new DepartmentSummary(sqids.Encode(row.Id), row.Name)));
    }

    private static async Task<IResult> SaveAsync(string? id, HttpRequest request, IDbContextFactory<AppDbContext> factory,
        SqidsEncoder<long> sqids, CancellationToken ct)
    {
        long departmentId = 0;
        if (id is not null && !DepartmentMetadata.TryDecode(id, sqids, out departmentId))
            return TypedResults.BadRequest(DepartmentMetadata.InvalidId);

        if (request.ContentLength > BodyLimit)
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        if (!request.HasJsonContentType())
            return TypedResults.BadRequest(InvalidJson);

        string? input;
        try
        {
            var buffer = new byte[BodyLimit + 1];
            var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
            if (length > BodyLimit)
                return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
            using var json = JsonDocument.Parse(buffer.AsMemory(0, length));
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                return TypedResults.BadRequest(InvalidJson);
            var properties = json.RootElement.EnumerateObject();
            if (!properties.MoveNext() || !properties.Current.NameEquals("name") ||
                properties.Current.Value.ValueKind != JsonValueKind.String)
                return TypedResults.BadRequest(InvalidJson);
            input = properties.Current.Value.GetString();
            if (properties.MoveNext())
                return TypedResults.BadRequest(InvalidJson);
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return TypedResults.BadRequest(InvalidJson);
        }

        var name = DepartmentMetadata.NormalizeName(input);
        if (name is null)
            return TypedResults.BadRequest(DepartmentMetadata.InvalidName);

        await using var db = await factory.CreateDbContextAsync(ct);
        var department = id is null ? new Department() : await db.Departments.SingleOrDefaultAsync(row => row.Id == departmentId, ct);
        if (department is null)
            return TypedResults.NotFound();

        department.Name = name;
        if (id is null)
            db.Departments.Add(department);
        else
            db.Entry(department).Property(row => row.Name).IsModified = true;
        // A case-only rename keeps the same key. The index arbitrates conflicts with other rows.
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return TypedResults.NotFound();
        }
        catch (DbUpdateException error) when (DepartmentMetadata.IsConstraintViolation(error,
            PostgresErrorCodes.UniqueViolation, DepartmentConfiguration.NameIndex))
        {
            return TypedResults.Conflict(DuplicateName);
        }

        var saved = new DepartmentSummary(sqids.Encode(department.Id), department.Name);
        return id is null ? TypedResults.Json(saved, statusCode: StatusCodes.Status201Created) : TypedResults.Ok(saved);
    }

    private static async Task<IResult> RemoveAsync(string id, IDbContextFactory<AppDbContext> factory,
        SqidsEncoder<long> sqids, CancellationToken ct)
    {
        if (!DepartmentMetadata.TryDecode(id, sqids, out var departmentId))
            return TypedResults.BadRequest(DepartmentMetadata.InvalidId);

        await using var db = await factory.CreateDbContextAsync(ct);
        try
        {
            // Let the database check every reference, including retained rows. No tracked relationship is cleared.
            var deleted = await db.Departments.Where(row => row.Id == departmentId).ExecuteDeleteAsync(ct);
            return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
        }
        catch (Exception error) when (DepartmentMetadata.IsConstraintViolation(error,
            PostgresErrorCodes.ForeignKeyViolation, DepartmentMetadata.CourseForeignKey))
        {
            return TypedResults.Conflict(InUse);
        }
    }
}
