using System.Data;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Api.Services.Courses;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Content;

public interface IAssignmentManagementService
{
    Task<Result<ManagedAssignmentResponse>> CreateAsync(long moduleId, Guid operationId, AssignmentCreation input, CancellationToken ct);
    Task<Result<ManagedAssignmentResponse?>> RecoverAsync(long moduleId, Guid operationId, CancellationToken ct);
    Task<ManagedAssignmentResponse?> GetAsync(long activityId, CancellationToken ct);
    Task<ManagedAssignmentResponse?> UpdateAsync(long activityId, LessonText text, CancellationToken ct);
    Task<ManagedAssignmentResponse?> SetPublicationAsync(long activityId, bool published, CancellationToken ct);
}

public class AssignmentManagementService(
    IDbContextFactory<AppDbContext> dbFactory, CurrentUserService currentUser, SqidsEncoder<long> sqids)
    : IAssignmentManagementService
{
    private static readonly Error Reserved = new("assignment.creation_operation_reserved",
        "This creation operation is reserved for an unavailable assignment.");

    public async Task<Result<ManagedAssignmentResponse>> CreateAsync(long moduleId, Guid operationId,
        AssignmentCreation input, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var module = OwnedModule(db, moduleId);
        if (!await module.AnyAsync(ct))
            return Result.Failure<ManagedAssignmentResponse>(ResultError.NotFound);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await ActivityService.LockAppendAsync(db, moduleId, ct);
        if (!await module.AnyAsync(ct))
            return Result.Failure<ManagedAssignmentResponse>(ResultError.NotFound);

        var fingerprint = input.Fingerprint();
        var existing = await FindReservationAsync(db, moduleId, operationId, ct);
        if (existing is not null)
        {
            var saved = await ReadAsync(OwnedAssignment(db, existing.Id), ct);
            if (saved is null)
                return Result.Failure<ManagedAssignmentResponse>(Reserved);
            return existing.CreationFingerprint == fingerprint
                ? Result.Success(saved)
                : Result.Failure<ManagedAssignmentResponse>("assignment.creation_operation_conflict",
                    "This creation operation was already used with different assignment settings or content.");
        }

        var lastOrder = await db.CourseActivities.Where(a => a.ModuleId == moduleId)
            .MaxAsync(a => (int?)a.OrderIndex, ct);
        if (lastOrder == int.MaxValue)
            return Result.Failure<ManagedAssignmentResponse>("assignment.order_exhausted", "This module has no remaining activity positions.");

        var activity = new CourseActivity
        {
            ModuleId = moduleId,
            Type = ActivityType.Assignment,
            Title = input.Text.Title,
            OrderIndex = (lastOrder ?? -1) + 1,
            IsPublished = false,
            CreationOperationId = operationId,
            CreationFingerprint = fingerprint,
            Assignment = new Assignment
            {
                InstructionsMD = input.Text.ContentMarkdown,
                SubmissionType = input.Mode,
                AllowedExtensions = input.AllowedExtensions,
                MaxFileSizeKb = input.MaxFileSizeKb,
                MaxFileCount = input.MaxFileCount,
                MinTextLength = input.MinTextLength,
                MaxTextLength = input.MaxTextLength,
                OpenDate = input.OpenDate,
                CloseDate = input.CloseDate
            }
        };
        db.CourseActivities.Add(activity);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Success(ToManaged(activity, activity.Assignment));
    }

    public async Task<Result<ManagedAssignmentResponse?>> RecoverAsync(long moduleId, Guid operationId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await OwnedModule(db, moduleId).AnyAsync(ct))
            return Result.Failure<ManagedAssignmentResponse?>(ResultError.NotFound);

        var existing = await FindReservationAsync(db, moduleId, operationId, ct);
        if (existing is null)
            return Result.Success<ManagedAssignmentResponse?>(null);

        var saved = await ReadAsync(OwnedAssignment(db, existing.Id), ct);
        return saved is null ? Result.Failure<ManagedAssignmentResponse?>(Reserved) : Result.Success<ManagedAssignmentResponse?>(saved);
    }

    public async Task<ManagedAssignmentResponse?> GetAsync(long activityId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await ReadAsync(OwnedAssignment(db, activityId), ct);
    }

    public async Task<ManagedAssignmentResponse?> UpdateAsync(long activityId, LessonText text, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = OwnedAssignment(db, activityId);
        // Take the activity row lock first, including for Markdown-only edits.
        var changed = await target.ExecuteUpdateAsync(set => set.SetProperty(a => a.Title, text.Title)
            .SetProperty(a => a.UpdatedAt, DateTime.UtcNow), ct);
        if (changed == 0)
            return null;

        changed = await db.Assignments.Where(a => target.Any(activity => activity.Id == a.ActivityId))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.InstructionsMD, text.ContentMarkdown)
                .SetProperty(a => a.UpdatedAt, DateTime.UtcNow), ct);
        if (changed == 0)
            return null;

        var saved = await ReadAsync(target, ct);
        if (saved is not null)
            await transaction.CommitAsync(ct);
        return saved;
    }

    public async Task<ManagedAssignmentResponse?> SetPublicationAsync(long activityId, bool published, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = OwnedAssignment(db, activityId);
        var changed = await target.ExecuteUpdateAsync(set => set.SetProperty(a => a.IsPublished, published)
            .SetProperty(a => a.UpdatedAt, a => a.IsPublished == published ? a.UpdatedAt : DateTime.UtcNow), ct);
        var saved = changed == 0 ? null : await ReadAsync(target, ct);
        if (saved is not null)
            await transaction.CommitAsync(ct);
        return saved;
    }

    private IQueryable<CourseModule> OwnedModule(AppDbContext db, long moduleId) => db.CourseModules
        .Where(m => m.Id == moduleId && !m.IsDeleted && !m.Course.IsDeleted && m.Course.InstructorId == currentUser.UserId);

    private IQueryable<CourseActivity> OwnedAssignment(AppDbContext db, long activityId) => db.CourseActivities
        .Where(a => a.Id == activityId && a.Type == ActivityType.Assignment && !a.IsDeleted &&
            !a.Module.IsDeleted && !a.Module.Course.IsDeleted && a.Module.Course.InstructorId == currentUser.UserId &&
            a.Assignment != null && !a.Assignment.IsDeleted && a.Lesson == null && a.Assessment == null && a.Problem == null);

    private static Task<CourseActivity?> FindReservationAsync(AppDbContext db, long moduleId, Guid operationId,
        CancellationToken ct) => db.CourseActivities.IgnoreQueryFilters().AsNoTracking()
        .SingleOrDefaultAsync(a => a.ModuleId == moduleId && a.CreationOperationId == operationId, ct);

    private async Task<ManagedAssignmentResponse?> ReadAsync(IQueryable<CourseActivity> target, CancellationToken ct)
    {
        var row = await target.AsNoTracking().Include(a => a.Assignment).SingleOrDefaultAsync(ct);
        return row?.Assignment is { } assignment ? ToManaged(row, assignment) : null;
    }

    private ManagedAssignmentResponse ToManaged(CourseActivity activity, Assignment assignment) =>
        new(sqids.Encode(activity.Id), sqids.Encode(activity.ModuleId), activity.Title, activity.OrderIndex,
            activity.IsPublished, assignment.InstructionsMD, activity.CreationOperationId, assignment.SubmissionType.ToString(),
            assignment.AllowedExtensions, assignment.SubmissionType == SubmissionType.Text ? null : assignment.MaxFileSizeKb,
            assignment.MaxFileCount, assignment.MinTextLength, assignment.MaxTextLength, assignment.OpenDate, assignment.CloseDate);
}
