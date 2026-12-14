using System.Data;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sqids;

namespace Backend.Api.Services.Content;

public interface ILessonAttachmentService
{
    Task<LessonAttachmentResponse[]?> ListAsync(long activityId, CancellationToken ct);
    Task<LessonAttachmentRecoveryResponse?> RecoverAsync(long activityId, Guid operationId, CancellationToken ct);
    Task<Result<LessonAttachmentResponse>> UploadAsync(long activityId, Guid operationId, IFormFile file, CancellationToken ct);
    Task<bool> RemoveAsync(long activityId, long fileId, CancellationToken ct);
    Task<IResult?> DownloadAsync(long activityId, long fileId, CancellationToken ct);
}

public sealed class LessonAttachmentService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUser,
    IFileService files,
    SqidsEncoder<long> sqids,
    ILogger<LessonAttachmentService> logger) : ILessonAttachmentService
{
    public async Task<LessonAttachmentResponse[]?> ListAsync(long activityId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await OwnedLesson(db, activityId).AsNoTracking().AsSingleQuery()
            .Select(l => l.Attachments.Where(a => !a.IsDeleted && !a.File.IsDeleted).OrderBy(a => a.Id)
                .Select(a => new { a.FileAssetId, a.File.OriginalFileName, a.File.SizeInBytes, a.File.StoragePath }).ToList())
            .SingleOrDefaultAsync(ct);
        return rows?.Where(a => files.IsLessonAttachmentPath(a.StoragePath))
            .Select(a => new LessonAttachmentResponse(sqids.Encode(a.FileAssetId), a.OriginalFileName, a.SizeInBytes)).ToArray();
    }

    public async Task<LessonAttachmentRecoveryResponse?> RecoverAsync(long activityId, Guid operationId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var owned = OwnedLesson(db, activityId);
        var history = db.LessonAttachments.IgnoreQueryFilters().Where(a => a.UploadOperationId == operationId);
        var row = await owned.AsNoTracking().Select(lesson => new
        {
            Attachment = history.Where(a => a.LessonId == lesson.Id).Select(a => new
            {
                Removed = a.IsDeleted || a.File.IsDeleted,
                a.FileAssetId, a.File.OriginalFileName, a.File.SizeInBytes, a.File.StoragePath
            }).SingleOrDefault()
        }).SingleOrDefaultAsync(ct);
        if (row is null)
            return null;
        if (row.Attachment is not { } attachment)
            return new("absent");
        if (attachment.Removed)
            return new("removed");
        return files.IsLessonAttachmentPath(attachment.StoragePath)
            ? new("saved", new(sqids.Encode(attachment.FileAssetId), attachment.OriginalFileName, attachment.SizeInBytes))
            : null;
    }

    public async Task<Result<LessonAttachmentResponse>> UploadAsync(
        long activityId, Guid operationId, IFormFile file, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var owned = OwnedLesson(db, activityId);
        if (!await owned.AnyAsync(ct))
            return Result.Failure<LessonAttachmentResponse>(ResultError.NotFound);

        var staged = await files.StageLessonAttachmentAsync(file, currentUser.UserId, ct);
        if (staged.Value is not { } asset)
            return Result.Failure<LessonAttachmentResponse>(staged.Error!);

        var preserveBytes = false;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await LockAsync(db, activityId, ct);
            var lessonId = await owned.Select(l => (long?)l.Id).SingleOrDefaultAsync(ct);
            if (lessonId is null)
                return Result.Failure<LessonAttachmentResponse>(ResultError.NotFound);

            var existing = await db.LessonAttachments.IgnoreQueryFilters().AsNoTracking().Include(a => a.File)
                .SingleOrDefaultAsync(a => a.LessonId == lessonId && a.UploadOperationId == operationId, ct);
            if (existing is not null)
            {
                if (existing.IsDeleted || existing.File.IsDeleted || !files.IsLessonAttachmentPath(existing.File.StoragePath) ||
                    !LessonAttachmentPolicy.SameUpload(existing.File, asset))
                    return Result.Failure<LessonAttachmentResponse>("lesson.attachment_operation_conflict",
                        "This upload operation is already reserved for a different or removed attachment.");
                return Result.Success(ToResponse(existing.File));
            }

            var liveCount = await db.LessonAttachments.CountAsync(a => a.LessonId == lessonId && !a.File.IsDeleted, ct);
            if (liveCount >= LessonAttachmentPolicy.MaxCount)
                return Result.Failure<LessonAttachmentResponse>("lesson.attachment_limit", "A lesson can have up to five attachments.");

            db.LessonAttachments.Add(new LessonAttachment { LessonId = lessonId.Value, File = asset, UploadOperationId = operationId });
            await db.SaveChangesAsync(ct);
            var response = ToResponse(asset);
            ct.ThrowIfCancellationRequested();
            // Once commit starts, losing its acknowledgment is compatible with a committed file reference.
            preserveBytes = true;
            await tx.CommitAsync(CancellationToken.None);
            return Result.Success(response);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !preserveBytes)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (ex is PostgresException postgres && postgres.SqlState.StartsWith("23", StringComparison.Ordinal))
                preserveBytes = false; // The server explicitly rejected a constraint.
            logger.LogError(ex, "Could not confirm lesson attachment upload {OperationId} for activity {ActivityId}.", operationId, activityId);
            return Result.Failure<LessonAttachmentResponse>("lesson.attachment_save_failed",
                "The attachment upload could not be confirmed. Check the saved upload before retrying.");
        }
        finally
        {
            if (!preserveBytes)
                files.RemoveStoredLessonAttachment(asset);
        }
    }

    public async Task<bool> RemoveAsync(long activityId, long fileId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await LockAsync(db, activityId, ct);
        var owned = OwnedLesson(db, activityId);
        var attachment = await db.LessonAttachments.IgnoreQueryFilters().Include(a => a.File)
            .SingleOrDefaultAsync(a => a.FileAssetId == fileId && owned.Any(l => l.Id == a.LessonId), ct);
        if (attachment is null)
            return false;
        if (attachment.IsDeleted)
            return true;

        if (await db.AssignmentFiles.IgnoreQueryFilters().AnyAsync(a => a.FileId == fileId, ct) ||
            await db.Users.IgnoreQueryFilters().AnyAsync(u => u.AvatarFileId == fileId, ct) ||
            await db.Courses.IgnoreQueryFilters().AnyAsync(c => c.BackgroundFileId == fileId, ct))
        {
            logger.LogWarning("Lesson attachment {FileId} also belongs to a different file feature.", fileId);
            return false;
        }

        // A historical/corrupt record can refer to the same relative file under another asset identity.
        var path = attachment.File.StoragePath.Replace('\\', '/').ToLowerInvariant();
        var hasOtherPathReference = await db.FileAssets.IgnoreQueryFilters().AnyAsync(f => f.Id != fileId &&
            f.StoragePath.Replace("\\", "/").ToLower() == path, ct);

        db.LessonAttachments.Remove(attachment);
        if (!attachment.File.IsDeleted)
            db.FileAssets.Remove(attachment.File);
        await db.SaveChangesAsync(ct);
        ct.ThrowIfCancellationRequested();
        await tx.CommitAsync(CancellationToken.None);
        if (!hasOtherPathReference)
            files.RemoveStoredLessonAttachment(attachment.File);
        return true;
    }

    public async Task<IResult?> DownloadAsync(long activityId, long fileId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var lessons = LessonService.ReadableLesson(db, activityId, currentUser);
        var asset = await db.LessonAttachments.AsNoTracking()
            .Where(a => a.FileAssetId == fileId && !a.File.IsDeleted && lessons.Any(l => l.Id == a.LessonId))
            .Select(a => a.File).SingleOrDefaultAsync(ct);
        return asset is null ? null : files.OpenLessonAttachment(asset);
    }

    private IQueryable<Lesson> OwnedLesson(AppDbContext db, long activityId) =>
        LessonService.OwnedLesson(db, activityId, currentUser.UserId).Select(a => a.Lesson!);

    private LessonAttachmentResponse ToResponse(FileAsset file) =>
        new(sqids.Encode(file.Id), file.OriginalFileName, file.SizeInBytes);

    private static Task LockAsync(AppDbContext db, long activityId, CancellationToken ct)
    {
        var key = FormattableString.Invariant($"vp-lms:lesson-attachments:{activityId}");
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }
}
