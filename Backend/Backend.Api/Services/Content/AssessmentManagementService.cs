using System.Data;
using System.Globalization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Api.Services.Common;
using Backend.Api.Services.Courses;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using Sqids;

namespace Backend.Api.Services.Content;

public interface IAssessmentManagementService
{
    Task<Result<ManagedAssessmentResponse>> CreateAsync(long moduleId, Guid operationId, AssessmentSettings input, CancellationToken ct);
    Task<Result<ManagedAssessmentResponse?>> RecoverAsync(long moduleId, Guid operationId, CancellationToken ct);
    Task<ManagedAssessmentResponse?> GetAsync(long activityId, CancellationToken ct);
    Task<Result<ManagedAssessmentResponse>> UpdateAsync(long activityId, AssessmentSettingsUpdateRequest request, CancellationToken ct);
}

public sealed class AssessmentManagementService(
    IDbContextFactory<AppDbContext> dbFactory, CurrentUserService currentUser, SqidsEncoder<long> sqids)
    : IAssessmentManagementService
{
    private static readonly Error Reserved = new("assessment.creation_operation_reserved",
        "This creation operation is reserved for an unavailable assessment.");

    public async Task<Result<ManagedAssessmentResponse>> CreateAsync(long moduleId, Guid operationId,
        AssessmentSettings input, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var module = OwnedModule(db, moduleId);
        if (!await module.AnyAsync(ct))
            return Result.Failure<ManagedAssessmentResponse>(ResultError.NotFound);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await ActivityService.LockAppendAsync(db, moduleId, ct);
        if (!await module.AnyAsync(ct))
            return Result.Failure<ManagedAssessmentResponse>(ResultError.NotFound);

        var fingerprint = input.Fingerprint();
        var existing = await FindReservationAsync(db, moduleId, operationId, ct);
        if (existing is not null)
        {
            var saved = await ReadAsync(db, existing.Id, ct);
            if (saved is null)
                return Result.Failure<ManagedAssessmentResponse>(Reserved);
            return existing.CreationFingerprint == fingerprint
                ? Result.Success(saved)
                : Result.Failure<ManagedAssessmentResponse>("assessment.creation_operation_conflict",
                    "This creation operation was already used with different assessment settings.");
        }

        var lastOrder = await db.CourseActivities.Where(a => a.ModuleId == moduleId).MaxAsync(a => (int?)a.OrderIndex, ct);
        if (lastOrder == int.MaxValue)
            return Result.Failure<ManagedAssessmentResponse>("assessment.order_exhausted", "This module has no remaining activity positions.");

        var assessment = new Assessment();
        ApplySettings(assessment, input);
        var activity = new CourseActivity
        {
            ModuleId = moduleId,
            Type = ActivityType.Assessment,
            Title = input.Title,
            OrderIndex = (lastOrder ?? -1) + 1,
            IsPublished = false,
            CreationOperationId = operationId,
            CreationFingerprint = fingerprint,
            Assessment = assessment
        };
        db.CourseActivities.Add(activity);
        await db.SaveChangesAsync(ct);
        // Read the stored timestamp at PostgreSQL precision before issuing its revision.
        await db.Entry(activity).ReloadAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Success(ToManaged(activity, assessment, sqids));
    }

    public async Task<Result<ManagedAssessmentResponse?>> RecoverAsync(long moduleId, Guid operationId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await OwnedModule(db, moduleId).AnyAsync(ct))
            return Result.Failure<ManagedAssessmentResponse?>(ResultError.NotFound);

        var existing = await FindReservationAsync(db, moduleId, operationId, ct);
        if (existing is null)
            return Result.Success<ManagedAssessmentResponse?>(null);

        var saved = await ReadAsync(db, existing.Id, ct);
        return saved is null ? Result.Failure<ManagedAssessmentResponse?>(Reserved) : Result.Success<ManagedAssessmentResponse?>(saved);
    }

    public async Task<ManagedAssessmentResponse?> GetAsync(long activityId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await ReadAsync(db, activityId, ct);
    }

    public async Task<Result<ManagedAssessmentResponse>> UpdateAsync(long activityId, AssessmentSettingsUpdateRequest request, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await AssessmentSettingsLock.AcquireAsync(db, activityId, shared: false, ct);
        var target = OwnedAssessment(db, activityId, currentUser.UserId);
        var activity = await target.Include(a => a.Assessment).SingleOrDefaultAsync(ct);
        if (activity?.Assessment is not { } assessment)
            return Result.Failure<ManagedAssessmentResponse>(ResultError.NotFound);
        if (string.IsNullOrEmpty(request.ExpectedRevision))
            return Result.Failure<ManagedAssessmentResponse>("assessment.settings_revision_required", "Read the current settings before saving.");
        if (request.ExpectedRevision != RevisionOf(activity))
            return StaleSettings();

        var current = new AssessmentSettings(activity.Title, assessment.Description, assessment.TimeLimitMinutes,
            assessment.MaxAttempts, assessment.AvailableFrom, assessment.AvailableUntil, assessment.ShowResults);
        var validated = AssessmentSettings.Normalize(request, current);
        if (validated.Value is not { } input)
            return Result.Failure<ManagedAssessmentResponse>(validated.Error!);

        // Advance the activity timestamp even for subtype-only and no-op saves. Bypass EF's wall-clock
        // audit stamping on this row so rapid writes, a clock reversal, or a return to old values can't reuse a revision.
        if (NextRevisionTime(activity.UpdatedAt) is not { } revisedAt)
            return Result.Failure<ManagedAssessmentResponse>("assessment.settings_revision_exhausted", "The settings revision cannot be advanced.");
        var changed = await target.Where(a => a.UpdatedAt == activity.UpdatedAt).ExecuteUpdateAsync(setters => setters
            .SetProperty(a => a.Title, input.Title)
            .SetProperty(a => a.UpdatedAt, revisedAt), ct);
        if (changed == 0)
            return StaleSettings();

        ApplySettings(assessment, input);
        await db.SaveChangesAsync(ct);
        var saved = await ReadAsync(db, activityId, ct);
        if (saved is null)
            return Result.Failure<ManagedAssessmentResponse>(ResultError.NotFound);
        await transaction.CommitAsync(ct);
        return Result.Success(saved);
    }

    private static Result<ManagedAssessmentResponse> StaleSettings() => Result.Failure<ManagedAssessmentResponse>(
        "assessment.settings_stale", "The saved assessment settings changed. Check them before saving again.");

    internal static DateTime? NextRevisionTime(DateTime updatedAt)
    {
        var now = DateTime.UtcNow.Ticks;
        var minimum = updatedAt.Ticks + TimeSpan.TicksPerMicrosecond;
        var ticks = Math.Max(now - now % TimeSpan.TicksPerMicrosecond, minimum);
        return ticks < DateTime.MaxValue.Ticks ? new DateTime(ticks, DateTimeKind.Utc) : null;
    }

    internal static string RevisionOf(CourseActivity activity) => RevisionOf(activity.UpdatedAt);

    internal static string RevisionOf(DateTime timestamp) => timestamp.Ticks.ToString("x16", CultureInfo.InvariantCulture);

    private IQueryable<CourseModule> OwnedModule(AppDbContext db, long moduleId) => db.CourseModules
        .Where(m => m.Id == moduleId && !m.IsDeleted && !m.Course.IsDeleted && m.Course.InstructorId == currentUser.UserId);

    internal static IQueryable<CourseActivity> OwnedAssessment(AppDbContext db, long activityId, long ownerId) =>
        ActivityService.WithValidAssessmentAssociations(db.CourseActivities.Where(a => a.Id == activityId &&
            a.Type == ActivityType.Assessment && !a.IsDeleted && !a.Module.IsDeleted && !a.Module.Course.IsDeleted &&
            a.Module.Course.InstructorId == ownerId));

    private static Task<CourseActivity?> FindReservationAsync(AppDbContext db, long moduleId, Guid operationId,
        CancellationToken ct) => db.CourseActivities.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(a => a.ModuleId == moduleId && a.CreationOperationId == operationId, ct);

    private async Task<ManagedAssessmentResponse?> ReadAsync(AppDbContext db, long activityId, CancellationToken ct)
    {
        var row = await OwnedAssessment(db, activityId, currentUser.UserId).AsNoTracking().Include(a => a.Assessment).SingleOrDefaultAsync(ct);
        return row?.Assessment is { } assessment ? ToManaged(row, assessment, sqids) : null;
    }

    private static void ApplySettings(Assessment assessment, AssessmentSettings input)
    {
        assessment.Description = input.Description;
        assessment.TimeLimitMinutes = input.TimeLimitMinutes;
        assessment.MaxAttempts = input.MaxAttempts;
        assessment.AvailableFrom = input.AvailableFrom;
        assessment.AvailableUntil = input.AvailableUntil;
        assessment.ShowResults = input.ShowResults;
    }

    internal static ManagedAssessmentResponse ToManaged(CourseActivity activity, Assessment assessment, SqidsEncoder<long> sqids) =>
        new(sqids.Encode(activity.Id), sqids.Encode(activity.ModuleId), activity.Title, assessment.Description, activity.OrderIndex,
            activity.IsPublished, activity.CreationOperationId, assessment.TimeLimitMinutes, assessment.MaxAttempts,
            assessment.AvailableFrom, assessment.AvailableUntil, assessment.ShowResults, AssessmentPassword.IsConfigured(assessment),
            RevisionOf(activity));
}
