using System.Buffers;
using System.Security.Cryptography;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backend.Api.Services.Content;

public interface IFileService
{
    public Task<Result<long>> UploadAsync(
        Stream stream,
        string originalFileName,
        string contentType,
        long userId,
        FileCategory category,
        CancellationToken ct = default);

    public Task<Result<FileAsset>> StageAssignmentFileAsync(IFormFile file, long userId, CancellationToken ct);

    Task<Result<FileAsset>> StageLessonAttachmentAsync(IFormFile file, long userId, CancellationToken ct);
    bool IsLessonAttachmentPath(string storagePath);
    IResult? OpenLessonAttachment(FileAsset file);
    void RemoveStoredLessonAttachment(FileAsset file);

    public void RemoveStoredFile(FileAsset file);

    public Task<IResult?> GetFileAsync(long fileId, HttpContext context, CancellationToken ct = default);

    public Task<IResult?> GetInstructorAttachmentAsync(long submissionId, long fileId, CancellationToken ct = default);

    public Task DeleteAsync(long fileId, CancellationToken ct = default);

    public Task<Stream> ReadAsync(string storagePath);
}

public class FileService(
    IOptions<Core.Common.FileOptions> fileOptions,
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUser,
    IAuthorizationService authorization,
    ILogger<FileService> logger) : IFileService
{
    private readonly string _root = Path.GetFullPath(fileOptions.Value.RootPath);
    private readonly IDbContextFactory<AppDbContext> _dbFactory = dbFactory;

    public ILogger<FileService> _logger = logger;

    public async Task<Result<long>> UploadAsync(
        Stream stream,
        string originalFileName,
        string contentType,
        long userId,
        FileCategory category,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var staged = await StageAsync(stream, originalFileName, contentType, userId, category, ct);
        if (!staged.IsSuccess)
            return Result<long>.Failure(staged.Error!);

        var file = staged.Value!;
        try
        {
            db.FileAssets.Add(file);
            await db.SaveChangesAsync(ct);
            return Result.Success(file.Id);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            RemoveStoredFile(file);
            throw;
        }
        catch (Exception ex)
        {
            RemoveStoredFile(file);
            _logger.LogError(ex, "Failed to create file asset entry for {OriginalFileName}.", originalFileName);
            return Result<long>.Failure(new Error("file.persistence_failed", "Failed to save the file."));
        }
    }

    public async Task<Result<FileAsset>> StageAssignmentFileAsync(IFormFile file, long userId, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        return await StageAsync(stream, file.FileName, file.ContentType, userId, FileCategory.AssignmentSubmission, ct);
    }

    public async Task<Result<FileAsset>> StageLessonAttachmentAsync(IFormFile file, long userId, CancellationToken ct)
    {
        if (LessonAttachmentPolicy.Validate(file.FileName, file.Length) is { } error)
            return Result.Failure<FileAsset>(error);

        await using var stream = file.OpenReadStream();
        return await StageAsync(stream, file.FileName, LessonAttachmentPolicy.DownloadType, userId,
            FileCategory.LessonAttachment, ct, LessonAttachmentPolicy.MaxFileBytes);
    }

    private async Task<Result<FileAsset>> StageAsync(Stream stream, string originalFileName, string contentType,
        long userId, FileCategory category, CancellationToken ct, long? maxBytes = null)
    {
        var extension = Path.GetExtension(originalFileName);
        var fileName = $"{Guid.NewGuid():N}{extension}";
        var today = DateTime.UtcNow;
        var relativeDirectory = Path.Combine(
            GetFolder(category),
            today.Year.ToString(),
            today.Month.ToString("00"));
        var directory = Path.Combine(_root, relativeDirectory);

        try
        {
            if (category == FileCategory.LessonAttachment)
                CreateLessonStorageDirectory(relativeDirectory);
            else
                Directory.CreateDirectory(directory);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create directory.");
            return Result<FileAsset>.Failure(new Error("file.dir_creation_failed", "Failed to create directory."));
        }


        var relativePath = Path.Combine(relativeDirectory, fileName);
        var absolutePath = Path.Combine(_root, relativePath);
        long size = 0;
        var ownsFile = false;
        var staged = false;

        string hash;
        try
        {
            await using (var output = new FileStream(absolutePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
            {
                ownsFile = true;
                using var sha = SHA256.Create();
                await using var crypto = new CryptoStream(output, sha, CryptoStreamMode.Write);
                var buffer = ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    int read;
                    while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                    {
                        size += read;
                        if (size > maxBytes)
                            return Result.Failure<FileAsset>(LessonAttachmentPolicy.InvalidSize);
                        await crypto.WriteAsync(buffer.AsMemory(0, read), ct);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                if (maxBytes.HasValue && size == 0)
                    return Result.Failure<FileAsset>(LessonAttachmentPolicy.InvalidSize);
                await crypto.FlushFinalBlockAsync(ct);
                hash = Convert.ToHexString(sha.Hash!);
            }
            staged = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to write to path {Path}.", absolutePath);
            return Result<FileAsset>.Failure(new Error("file.file_write_error", "Failed to write file."));
        }
        finally
        {
            if (ownsFile && !staged)
                RemoveStoredFileAtPath(absolutePath);
        }

        return Result.Success(new FileAsset
        {
            UserId = userId,
            OriginalFileName = originalFileName,
            StoragePath = relativePath.Replace('\\', '/'),
            ContentType = contentType,
            SizeInBytes = size,
            Sha256Hash = hash
        });
    }

    public void RemoveStoredFile(FileAsset file) =>
        RemoveStoredFileAtPath(Path.Combine(_root, file.StoragePath));

    private void CreateLessonStorageDirectory(string relativeDirectory)
    {
        Directory.CreateDirectory(_root);
        var directory = _root;
        foreach (var segment in relativeDirectory.Split(Path.DirectorySeparatorChar))
        {
            directory = Path.Combine(directory, segment);
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Lesson storage contains a redirected directory.");
        }
    }

    public void RemoveStoredLessonAttachment(FileAsset file)
    {
        if (ResolveLessonAttachment(file) is { } path)
            RemoveStoredFileAtPath(path);
    }

    public IResult? OpenLessonAttachment(FileAsset file) =>
        ResolveLessonAttachment(file) is { } path
            ? OpenFileResult(file, path, LessonAttachmentPolicy.DownloadType)
            : null;

    public bool IsLessonAttachmentPath(string storagePath) => ResolveLessonPath(storagePath) is not null;

    private string? ResolveLessonAttachment(FileAsset file)
    {
        var path = ResolveLessonPath(file.StoragePath);
        return path is not null && FileStoragePath.IsRegularFile(_root, path) ? path : null;
    }

    private string? ResolveLessonPath(string storagePath) =>
        FileStoragePath.Resolve(_root, storagePath) is { } path && IsInCategory(path, FileCategory.LessonAttachment)
            ? path
            : null;

    private void RemoveStoredFileAtPath(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to remove stored file at {Path}.", path);
        }
    }

    public Task<Stream> ReadAsync(string storagePath)
    {
        var path = Path.Combine(_root, storagePath);
        Stream stream = File.OpenRead(path);
        return Task.FromResult(stream);
    }

    public async Task<IResult?> GetFileAsync(long fileId, HttpContext context, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var file = await db.FileAssets
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == fileId, ct);
        if (file is null) return null;

        var path = FileStoragePath.Resolve(_root, file.StoragePath);
        if (path is null)
            return null;
        if (await IsLessonAsset(db, fileId, path, ct))
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return null;
        }

        var assignmentLinks = db.AssignmentFiles.IgnoreQueryFilters().Where(link => link.FileId == fileId);
        if (IsInCategory(path, FileCategory.AssignmentSubmission) ||
            await assignmentLinks.AnyAsync(ct))
        {
            context.Response.Headers.CacheControl = "private, no-store";
            if (context.User.Identity?.IsAuthenticated != true ||
                !(await authorization.AuthorizeAsync(context.User, "IsStudent")).Succeeded)
                return null;

            var userId = currentUser.UserId;
            if (file.UserId != userId ||
                !await assignmentLinks.AnyAsync(link => !link.IsDeleted && !link.Submission.IsDeleted &&
                    link.Submission.UserId == userId && StudentAssignmentAccess.Query(db, userId)
                        .Any(assignment => assignment.Id == link.Submission.AssignmentId), ct))
                return null;
        }
        else if (!IsInCategory(path, FileCategory.Avatar) && !IsInCategory(path, FileCategory.CourseThumbnail) &&
                 !IsInCategory(path, FileCategory.CourseBackground))
        {
            return null;
        }

        return FileStoragePath.IsRegularFile(_root, path) ? OpenFileResult(file, path) : null;
    }

    public async Task<IResult?> GetInstructorAttachmentAsync(long submissionId, long fileId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var file = await InstructorSubmissionAccess.Files(db, currentUser.UserId)
            .AsNoTracking()
            .Where(link => link.SubmissionId == submissionId && link.FileId == fileId)
            .Select(link => link.File)
            .FirstOrDefaultAsync(ct);
        if (file is null || FileStoragePath.Resolve(_root, file.StoragePath) is not { } path ||
            await IsLessonAsset(db, fileId, path, ct))
            return null;
        return FileStoragePath.IsRegularFile(_root, path) ? OpenFileResult(file, path) : null;
    }

    private Task<bool> IsLessonAsset(AppDbContext db, long fileId, string path, CancellationToken ct) =>
        IsInCategory(path, FileCategory.LessonAttachment) ? Task.FromResult(true) :
            db.LessonAttachments.IgnoreQueryFilters().AnyAsync(link => link.FileAssetId == fileId, ct);

    private bool IsInCategory(string path, FileCategory category) =>
        FileStoragePath.IsBelow(Path.Combine(_root, GetFolder(category)), path);

    private static IResult? OpenFileResult(FileAsset file, string path, string? contentType = null)
    {
        try
        {
            var stream = File.OpenRead(path);
            return Results.File(stream, contentType ?? file.ContentType, fileDownloadName: file.OriginalFileName,
                enableRangeProcessing: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task DeleteAsync(long fileId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var file = await db.FileAssets
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == fileId, ct);
        if (file is null) return;

        var path = Path.Combine(_root, file.StoragePath);

        if (File.Exists(path))
            File.Delete(path);

        db.FileAssets.Remove(file);
        await db.SaveChangesAsync(ct);
    }

    static private string GetFolder(FileCategory category)
    {
        return category switch
        {
            FileCategory.Avatar => "avatars",

            FileCategory.CourseThumbnail => "course-thumbnails",

            FileCategory.CourseBackground => "course-backgrounds",

            FileCategory.LessonAttachment => "lesson-attachments",

            FileCategory.AssignmentSubmission => "submissions",

            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };
    }
}
