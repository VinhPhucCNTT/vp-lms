using System.Data;
using AutoMapper;
using Backend.Api.Core.Authorization;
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

public interface ILessonService
{
    public Task<LessonResponse?> GetLessonByIdAsync(long activityId, CancellationToken ct = default);

    Task<PaginatedResponse<InstructorActivityResponse>?> GetOwnedActivitiesAsync(long moduleId, PageRequest page, CancellationToken ct);
    Task<ManagedLessonResponse?> GetOwnedLessonAsync(long activityId, CancellationToken ct);
    Task<Result<ManagedLessonResponse?>> GetOwnedCreationAsync(long moduleId, Guid operationId, CancellationToken ct);
    Task<Result<ManagedLessonResponse>> CreateOwnedLessonAsync(long moduleId, LessonText text, Guid operationId, CancellationToken ct);
    Task<ManagedLessonResponse?> UpdateOwnedLessonAsync(long activityId, LessonText text, CancellationToken ct);
    Task<ManagedLessonResponse?> SetOwnedPublicationAsync(long activityId, bool isPublished, CancellationToken ct);
}

public class LessonService(
    IDbContextFactory<AppDbContext> dbFactory,
    IMapper mapper,
    IFileService files,
    SqidsEncoder<long> sqidsEncoder,
    CurrentUserService currentUser) : ILessonService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory = dbFactory;
    private readonly IMapper _mapper = mapper;

    public async Task<LessonResponse?> GetLessonByIdAsync(long activityId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var lesson = await ReadableLesson(db, activityId, currentUser).AsNoTracking().AsSingleQuery()
            .Select(l => new
            {
                l.Activity, l.ContentMarkdown,
                Attachments = l.Attachments.Where(a => !a.IsDeleted && !a.File.IsDeleted)
                    .OrderBy(a => a.Id)
                    .Select(a => new { a.FileAssetId, a.File.OriginalFileName, a.File.SizeInBytes, a.File.StoragePath }).ToList()
            })
            .SingleOrDefaultAsync(ct);

        return lesson is null
            ? null
            : new LessonResponse(
                _mapper.Map<ActivityDetailResponse>(lesson.Activity) with { Id = sqidsEncoder.Encode(lesson.Activity.Id) },
                new LessonInfo(lesson.ContentMarkdown, lesson.Attachments.Where(a => files.IsLessonAttachmentPath(a.StoragePath))
                    .Select(a => new LessonAttachmentResponse(sqidsEncoder.Encode(a.FileAssetId), a.OriginalFileName, a.SizeInBytes)).ToArray()));
    }

    internal static IQueryable<Lesson> ReadableLesson(AppDbContext db, long activityId, CurrentUserService user)
    {
        var courses = CourseAuthorization.ReadableCourses(db, user);
        var canOwn = CourseAuthorization.CanOwnCourse(user);
        var userId = user.UserId;
        return db.Lessons.Where(l => l.ActivityId == activityId && l.Activity.Type == ActivityType.Lesson &&
            !l.IsDeleted && !l.Activity.IsDeleted && !l.Activity.Module.IsDeleted && !l.Activity.Module.Course.IsDeleted)
            .Where(l => courses.Any(c => c.Id == l.Activity.Module.CourseId &&
                ((canOwn && c.InstructorId == userId) || (l.Activity.IsPublished && l.Activity.Module.IsPublished))));
    }

    public async Task<PaginatedResponse<InstructorActivityResponse>?> GetOwnedActivitiesAsync(long moduleId,
        PageRequest page, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var modules = OwnedModule(db, moduleId);
        if (!await modules.AnyAsync(ct))
            return null;

        var activities = ActivityService.InstructorListActivities(db)
            .Where(a => modules.Any(m => m.Id == a.ModuleId));
        var rows = await activities.OrderBy(a => a.OrderIndex).ThenBy(a => a.Id)
            .Skip((page.PageNumber - 1) * page.PageSize).Take(page.PageSize)
            .Select(a => new { a.Id, a.Type, a.Title, a.OrderIndex, a.IsPublished }).ToListAsync(ct);
        return new(page.PageNumber, page.PageSize, await activities.CountAsync(ct), rows.Select(a =>
            new InstructorActivityResponse(sqidsEncoder.Encode(a.Id), a.Type, a.Title, a.OrderIndex, a.IsPublished)).ToList());
    }

    public async Task<ManagedLessonResponse?> GetOwnedLessonAsync(long activityId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await ReadManagedAsync(OwnedLesson(db, activityId), ct);
    }

    public async Task<Result<ManagedLessonResponse?>> GetOwnedCreationAsync(long moduleId, Guid operationId,
        CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        // Classify the parent, reservation and managed lesson from the same snapshot.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await OwnedModule(db, moduleId).AnyAsync(ct))
            return Result.Failure<ManagedLessonResponse?>(ResultError.NotFound);

        var existing = await FindCreationAsync(db, moduleId, operationId, ct);
        if (existing is null)
            return Result.Success<ManagedLessonResponse?>(null);

        var saved = await ReadManagedAsync(OwnedLesson(db, existing.Id), ct);
        return saved is null ? Result.Failure<ManagedLessonResponse?>(ReservedCreation) : Result.Success<ManagedLessonResponse?>(saved);
    }

    public async Task<Result<ManagedLessonResponse>> CreateOwnedLessonAsync(long moduleId, LessonText text,
        Guid operationId, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var module = OwnedModule(db, moduleId);
        if (!await module.AnyAsync(ct))
            return Result.Failure<ManagedLessonResponse>(ResultError.NotFound);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await ActivityService.LockAppendAsync(db, moduleId, ct);
        if (!await module.AnyAsync(ct))
            return Result.Failure<ManagedLessonResponse>(ResultError.NotFound);

        var fingerprint = text.CreationFingerprint();
        var existing = await FindCreationAsync(db, moduleId, operationId, ct);
        if (existing is not null)
        {
            var saved = await ReadManagedAsync(OwnedLesson(db, existing.Id), ct);
            if (saved is null)
                return Result.Failure<ManagedLessonResponse>(ReservedCreation);
            return existing.CreationFingerprint == fingerprint
                ? Result.Success(saved)
                : Result.Failure<ManagedLessonResponse>("lesson.creation_operation_conflict",
                    "This creation operation was used with different lesson content or title.");
        }

        var lastOrder = await db.CourseActivities.Where(a => a.ModuleId == moduleId)
            .MaxAsync(a => (int?)a.OrderIndex, ct);
        if (lastOrder == int.MaxValue)
            return Result.Failure<ManagedLessonResponse>("lesson.order_exhausted", "This module has no remaining activity positions.");

        var activity = new CourseActivity
        {
            ModuleId = moduleId,
            Type = ActivityType.Lesson,
            Title = text.Title,
            OrderIndex = (lastOrder ?? -1) + 1,
            IsPublished = false,
            CreationOperationId = operationId,
            CreationFingerprint = fingerprint,
            Lesson = new Lesson { ContentMarkdown = text.ContentMarkdown }
        };
        db.CourseActivities.Add(activity);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Success(ToManaged(activity.Id, moduleId, activity.Title, activity.OrderIndex,
            activity.IsPublished, text.ContentMarkdown, operationId));
    }

    public async Task<ManagedLessonResponse?> UpdateOwnedLessonAsync(long activityId, LessonText text, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = OwnedLesson(db, activityId);
        // Always update the activity first so edits serialize even if the title is unchanged.
        var updated = await target.ExecuteUpdateAsync(set => set.SetProperty(a => a.Title, text.Title)
            .SetProperty(a => a.UpdatedAt, DateTime.UtcNow), ct);
        if (updated == 0)
            return null;

        var bodyUpdated = await db.Lessons.Where(l => target.Any(a => a.Id == l.ActivityId))
            .ExecuteUpdateAsync(set => set.SetProperty(l => l.ContentMarkdown, text.ContentMarkdown)
                .SetProperty(l => l.UpdatedAt, DateTime.UtcNow), ct);
        if (bodyUpdated == 0)
            return null;

        var saved = await ReadManagedAsync(target, ct);
        if (saved is not null)
            await transaction.CommitAsync(ct);
        return saved;
    }

    public async Task<ManagedLessonResponse?> SetOwnedPublicationAsync(long activityId, bool isPublished, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = OwnedLesson(db, activityId);
        var updated = await target.ExecuteUpdateAsync(set => set.SetProperty(a => a.IsPublished, isPublished)
            .SetProperty(a => a.UpdatedAt, a => a.IsPublished == isPublished ? a.UpdatedAt : DateTime.UtcNow), ct);
        var saved = updated == 0 ? null : await ReadManagedAsync(target, ct);
        if (saved is not null)
            await transaction.CommitAsync(ct);
        return saved;
    }

    private static readonly Error ReservedCreation = new("lesson.creation_operation_reserved", "This creation operation is reserved for an unavailable lesson.");

    private IQueryable<CourseModule> OwnedModule(AppDbContext db, long moduleId) => db.CourseModules
        .Where(m => m.Id == moduleId && !m.IsDeleted && !m.Course.IsDeleted && m.Course.InstructorId == currentUser.UserId);

    private IQueryable<CourseActivity> OwnedLesson(AppDbContext db, long activityId) =>
        OwnedLesson(db, activityId, currentUser.UserId);

    internal static IQueryable<CourseActivity> OwnedLesson(AppDbContext db, long activityId, long userId) => db.CourseActivities
        .Where(a => a.Id == activityId && a.Type == ActivityType.Lesson && !a.IsDeleted &&
            !a.Module.IsDeleted && !a.Module.Course.IsDeleted && a.Module.Course.InstructorId == userId &&
            a.Lesson != null && !a.Lesson.IsDeleted &&
            (a.Assignment == null || a.Assignment.IsDeleted) && (a.Assessment == null || a.Assessment.IsDeleted) &&
            (a.Problem == null || a.Problem.IsDeleted));

    private static Task<CourseActivity?> FindCreationAsync(AppDbContext db, long moduleId, Guid operationId, CancellationToken ct) =>
        db.CourseActivities.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(a => a.ModuleId == moduleId && a.CreationOperationId == operationId, ct);

    private async Task<ManagedLessonResponse?> ReadManagedAsync(IQueryable<CourseActivity> target, CancellationToken ct)
    {
        var row = await target.AsNoTracking().Select(a => new
        {
            a.Id, a.ModuleId, a.Title, a.OrderIndex, a.IsPublished, a.Lesson!.ContentMarkdown, a.CreationOperationId
        }).SingleOrDefaultAsync(ct);
        return row is null ? null : ToManaged(row.Id, row.ModuleId, row.Title, row.OrderIndex, row.IsPublished,
            row.ContentMarkdown, row.CreationOperationId);
    }

    private ManagedLessonResponse ToManaged(long id, long moduleId, string title, int orderIndex, bool isPublished,
        string contentMarkdown, Guid? operationId) => new(sqidsEncoder.Encode(id), sqidsEncoder.Encode(moduleId), title,
            orderIndex, isPublished, contentMarkdown, operationId);
}
