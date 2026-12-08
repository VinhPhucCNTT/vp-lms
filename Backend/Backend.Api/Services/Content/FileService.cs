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
    private readonly string _root = fileOptions.Value.RootPath;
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

    private async Task<Result<FileAsset>> StageAsync(Stream stream, string originalFileName, string contentType,
        long userId, FileCategory category, CancellationToken ct)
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

        string hash;
        try
        {
            await using var output = File.Create(absolutePath);
            using var sha = SHA256.Create();
            await using var crypto = new CryptoStream(output, sha, CryptoStreamMode.Write);
            var buffer = ArrayPool<byte>.Shared.Rent(81920); // Default buffer size of CopyToAsync()
            int read;

            try
            {
                while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    await crypto.WriteAsync(buffer.AsMemory(0, read), ct);
                    size += read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            await crypto.FlushFinalBlockAsync(ct);
            hash = Convert.ToHexString(sha.Hash!);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            RemoveStoredFileAtPath(absolutePath);
            throw;
        }
        catch (Exception ex)
        {
            RemoveStoredFileAtPath(absolutePath);
            _logger.LogError(ex, "Failed to write to path {Path}.", absolutePath);
            return Result<FileAsset>.Failure(new Error("file.file_write_error", "Failed to write file."));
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

        var assignmentLinks = db.AssignmentFiles.IgnoreQueryFilters().Where(link => link.FileId == fileId);
        var path = Path.GetFullPath(Path.Combine(_root, file.StoragePath.Replace('\\', '/')));
        var storagePath = Path.GetRelativePath(_root, path).Replace('\\', '/');
        if (storagePath.StartsWith(GetFolder(FileCategory.AssignmentSubmission) + "/", StringComparison.OrdinalIgnoreCase) ||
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

        return OpenFileResult(file, path);
    }

    public async Task<IResult?> GetInstructorAttachmentAsync(long submissionId, long fileId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var file = await InstructorSubmissionAccess.Files(db, currentUser.UserId)
            .AsNoTracking()
            .Where(link => link.SubmissionId == submissionId && link.FileId == fileId)
            .Select(link => link.File)
            .FirstOrDefaultAsync(ct);
        return file is null ? null : OpenFileResult(file, Path.GetFullPath(Path.Combine(_root, file.StoragePath.Replace('\\', '/'))));
    }

    private static IResult? OpenFileResult(FileAsset file, string path)
    {
        try
        {
            var stream = File.OpenRead(path);
            return Results.File(stream, file.ContentType, fileDownloadName: file.OriginalFileName,
                enableRangeProcessing: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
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
