using System.Data;
using AutoMapper;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Courses;

public interface IModuleService
{
    public Task<PaginatedResponse<ModuleResponse>?> GetCourseModulesAsync(long courseId, PageRequest page, CancellationToken ct = default);

    public Task<PaginatedResponse<ManagedModuleResponse>?> GetOwnedModulesAsync(long courseId, PageRequest page, Guid? creationOperationId, CancellationToken ct);

    public Task<Result<ModuleSetResponse>> CreateOwnedModuleAsync(long courseId, ModuleMetadata metadata, Guid operationId, CancellationToken ct);

    public Task<ModuleSetResponse?> UpdateOwnedModuleAsync(long moduleId, ModuleMetadata metadata, CancellationToken ct);

    public Task<ModuleSetResponse?> SetOwnedModulePublicationAsync(long moduleId, bool isPublished, CancellationToken ct);

    public Task<bool> DeleteModuleAsync(long moduleId, CancellationToken ct = default);

    public Task<bool> ReorderModuleAsync(long moduleId, int orderIndex, CancellationToken ct = default);

    public Task GetModuleProgressAsync(long moduleId, CancellationToken ct = default);
}

public class ModuleService(
    IDbContextFactory<AppDbContext> dbFactory,
    IMapper mapper,
    ICourseAuthorization courseAuthorization,
    CurrentUserService currentUser,
    SqidsEncoder<long> sqids) : IModuleService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory = dbFactory;
    private readonly IMapper _mapper = mapper;

    public async Task<PaginatedResponse<ModuleResponse>?> GetCourseModulesAsync(long courseId, PageRequest page, CancellationToken ct = default)
    {
        var access = await courseAuthorization.GetReadAccessAsync(courseId, ct);
        if (access is null)
            return null;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var modules = db.CourseModules
            .AsNoTracking()
            .Where(m => m.CourseId == courseId && !m.IsDeleted && !m.Course.IsDeleted)
            .Where(m => access.IsOwner || m.IsPublished);

        var list = await modules
            .OrderBy(m => m.OrderIndex).ThenBy(m => m.Id)
            .Skip((page.PageNumber - 1) * page.PageSize)
            .Take(page.PageSize)
            .Select(m => _mapper.Map<ModuleResponse>(m))
            .ToListAsync(ct);

        return new PaginatedResponse<ModuleResponse>(
            page.PageNumber,
            page.PageSize,
            await modules.CountAsync(ct),
            list);
    }

    public async Task<PaginatedResponse<ManagedModuleResponse>?> GetOwnedModulesAsync(long courseId, PageRequest page,
        Guid? creationOperationId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        if (!await OwnedCourse(db, courseId).AnyAsync(ct))
            return null;

        var modules = db.CourseModules.AsNoTracking()
            .Where(m => m.CourseId == courseId && !m.IsDeleted && !m.Course.IsDeleted && m.Course.InstructorId == currentUser.UserId);
        if (creationOperationId is { } operationId)
            modules = modules.Where(m => m.CreationOperationId == operationId);

        var activities = ActivityService.InstructorListActivities(db);
        var rows = await modules.OrderBy(m => m.OrderIndex).ThenBy(m => m.Id)
            .Skip((page.PageNumber - 1) * page.PageSize).Take(page.PageSize)
            .Select(m => new
            {
                m.Id, m.Title, m.Description, m.OrderIndex, m.IsPublished,
                ActivityCount = activities.Count(a => a.ModuleId == m.Id)
            }).ToListAsync(ct);
        var list = rows.Select(m => new ManagedModuleResponse(sqids.Encode(m.Id), m.Title, m.Description,
            m.OrderIndex, m.IsPublished, m.ActivityCount)).ToList();
        return new(page.PageNumber, page.PageSize, await modules.CountAsync(ct), list);
    }

    public async Task<Result<ModuleSetResponse>> CreateOwnedModuleAsync(long courseId, ModuleMetadata metadata,
        Guid operationId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        if (!await OwnedCourse(db, courseId).AnyAsync(ct))
            return Result.Failure<ModuleSetResponse>(ResultError.NotFound);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var lockKey = FormattableString.Invariant($"vp-lms:module-append:{courseId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        if (!await OwnedCourse(db, courseId).AnyAsync(ct))
            return Result.Failure<ModuleSetResponse>(ResultError.NotFound);

        var fingerprint = metadata.CreationFingerprint();
        var existing = await db.CourseModules.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(m => m.CourseId == courseId && m.CreationOperationId == operationId, ct);
        if (existing is not null)
        {
            if (existing.IsDeleted)
                return Result.Failure<ModuleSetResponse>("module.creation_operation_reserved", "This creation operation ID is already reserved.");
            if (existing.CreationFingerprint != fingerprint)
                return Result.Failure<ModuleSetResponse>("module.creation_operation_conflict", "This creation operation was used with different module details.");

            return Result.Success(_mapper.Map<ModuleSetResponse>(existing));
        }

        var lastOrder = await db.CourseModules.Where(m => m.CourseId == courseId && !m.IsDeleted)
            .MaxAsync(m => (int?)m.OrderIndex, ct);
        if (lastOrder == int.MaxValue)
            return Result.Failure<ModuleSetResponse>("module.order_exhausted", "This course has no remaining module order positions.");

        var module = new CourseModule
        {
            CourseId = courseId,
            Title = metadata.Title,
            Description = metadata.Description,
            OrderIndex = (lastOrder ?? -1) + 1,
            IsPublished = false,
            CreationOperationId = operationId,
            CreationFingerprint = fingerprint
        };
        db.CourseModules.Add(module);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Result.Success(_mapper.Map<ModuleSetResponse>(module));
    }

    public async Task<ModuleSetResponse?> UpdateOwnedModuleAsync(long moduleId, ModuleMetadata metadata, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = OwnedModule(db, moduleId);
        var count = await target.ExecuteUpdateAsync(set => set
            .SetProperty(m => m.Title, metadata.Title)
            .SetProperty(m => m.Description, metadata.Description)
            .SetProperty(m => m.UpdatedAt, m => m.Title == metadata.Title && m.Description == metadata.Description
                ? m.UpdatedAt : DateTime.UtcNow), ct);
        var saved = count == 0 ? null : await target.AsNoTracking().SingleAsync(ct);
        await transaction.CommitAsync(ct);

        return saved is null ? null : _mapper.Map<ModuleSetResponse>(saved);
    }

    public async Task<ModuleSetResponse?> SetOwnedModulePublicationAsync(long moduleId, bool isPublished, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = OwnedModule(db, moduleId);
        var count = await target.ExecuteUpdateAsync(set => set
            .SetProperty(m => m.IsPublished, isPublished)
            .SetProperty(m => m.UpdatedAt, m => m.IsPublished == isPublished ? m.UpdatedAt : DateTime.UtcNow), ct);
        var saved = count == 0 ? null : await target.AsNoTracking().SingleAsync(ct);
        await transaction.CommitAsync(ct);

        return saved is null ? null : _mapper.Map<ModuleSetResponse>(saved);
    }

    private IQueryable<Course> OwnedCourse(AppDbContext db, long courseId) =>
        db.Courses.Where(c => c.Id == courseId && !c.IsDeleted && c.InstructorId == currentUser.UserId);

    private IQueryable<CourseModule> OwnedModule(AppDbContext db, long moduleId) => db.CourseModules
        .Where(m => m.Id == moduleId && !m.IsDeleted && !m.Course.IsDeleted && m.Course.InstructorId == currentUser.UserId);

    public async Task<bool> DeleteModuleAsync(long moduleId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var module = await db.CourseModules.FirstOrDefaultAsync(m => m.Id == moduleId, cancellationToken: ct);
        if (module is null)
            return false;
        db.CourseModules.Remove(module);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ReorderModuleAsync(long moduleId, int orderIndex, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        try
        {
            var target = await db.CourseModules.FirstOrDefaultAsync(m => m.Id == moduleId, cancellationToken: ct);
            if (target == null) return false;

            var modules = db.CourseModules
                .Where(m => m.CourseId == target.CourseId);
            var count = await modules.CountAsync(cancellationToken: ct);

            if (orderIndex < 0) orderIndex = 0;
            orderIndex = Math.Min(orderIndex, count + 1);

            await modules
                .Where(m => m.OrderIndex >= orderIndex)
                .ExecuteUpdateAsync(m => m.SetProperty(m => m.OrderIndex, m => m.OrderIndex + 1), cancellationToken: ct);
            target.OrderIndex = orderIndex;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception)
        {
            await transaction.RollbackAsync(ct);
            return false;
        }

        return true;
    }

    public async Task GetModuleProgressAsync(long moduleId, CancellationToken ct = default)
    {
        // TODO: Implement
        throw new NotImplementedException();
    }

    static private async Task<bool> CanDeleteModuleAsync(CourseModule module, CancellationToken ct = default)
    {
        // TODO: Internally track if courses (and consequently it's dependents) can be deleted, otherwise archirve it, keeping all records instead.
        // => Implement CourseService.CanBeDeletedAsync()
        return true;
    }
}
