using System.Data;
using AutoMapper;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Api.Services.Content;
using Backend.Api.Services.Dashboard;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assignments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using ByteSizeLib;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sqids;

namespace Backend.Api.Services.Submissions;

public interface ISubmissionService
{
    public Task<PaginatedResponse<SubmissionResponse>> GetListAsync(long activityId, PageRequest page, CancellationToken ct = default);

    public Task<Result<SubmissionDetailResponse>> GetOwnDetailAsync(long activityId, CancellationToken ct = default);

    public Task<PaginatedResponse<InstructorSubmissionSummary>> GetInstructorAllAsync(PageRequest page, string? status, CancellationToken ct = default);

    public Task<InstructorSubmissionDetail?> GetInstructorDetailAsync(long submissionId, CancellationToken ct = default);

    public Task<PaginatedResponse<SubmissionResponse>> GetGradedAsync(long activityId, PageRequest page, CancellationToken ct = default);

    public Task<PaginatedResponse<SubmissionResponse>> GetUngradedAsync(long activityId, PageRequest page, CancellationToken ct = default);

    public Task<Result<SubmissionDetailResponse>> SubmitAsync(long activityId, SubmissionRequest request, CancellationToken ct = default);

    public Task<Result<AssignmentFileResponse>> UploadFileAsync(
        long activityId,
        IFormFile file,
        CancellationToken ct);

    public Task<bool> RemoveAsync(long activityId, CancellationToken ct = default);

    public Task<List<SubmissionResponse>> GetStudentPendingAsync(int count, CancellationToken ct = default);
}

public class SubmissionService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUserService,
    IFileService fileService,
    IDashboardService dashboardService,
    SqidsEncoder<long> sqidsEncoder,
    IMapper mapper,
    ILogger<SubmissionService> logger) : ISubmissionService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory = dbFactory;
    private readonly CurrentUserService _currentUserService = currentUserService;
    private readonly IFileService _fileService = fileService;
    private readonly SqidsEncoder<long> _sqidsEncoder = sqidsEncoder;
    private readonly IMapper _mapper = mapper;

    public readonly IDashboardService _dashboardService = dashboardService;

    public ILogger<SubmissionService> _logger = logger;

    public async Task<PaginatedResponse<SubmissionResponse>> GetListAsync(long activityId, PageRequest page, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var submissions = db.AssignmentSubmissions
            .AsNoTracking()
            .Where(s => s.Assignment.ActivityId == activityId)
            .Select(s => _mapper.Map<SubmissionResponse>(s));

        var list = await submissions
        .Skip((page.PageNumber - 1) * page.PageSize)
        .Take(page.PageSize)
        .ToListAsync(ct);

        return new PaginatedResponse<SubmissionResponse>(
            page.PageNumber,
            page.PageSize,
            await submissions.CountAsync(ct),
            list);
    }

    public async Task<Result<SubmissionDetailResponse>> GetOwnDetailAsync(long activityId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var assignment = await GetStudentAssignmentAsync(db, activityId, ct);
        if (assignment is null)
            return Result<SubmissionDetailResponse>.Failure(ResultError.NotFound, "Assignment not found.");

        var userId = _currentUserService.UserId;
        var submission = await db.AssignmentSubmissions
            .AsNoTracking()
            .Include(s => s.Grade)
            .FirstOrDefaultAsync(s => s.AssignmentId == assignment.Id && s.UserId == userId, ct);
        if (submission is null)
        {

            return Result<SubmissionDetailResponse>.Success(
                CreateSubmissionDetail(assignment, userId, null, []));
        }


        return Result.Success(await LoadSubmissionDetailAsync(db, assignment, submission, userId, ct));
    }

    public async Task<PaginatedResponse<InstructorSubmissionSummary>> GetInstructorAllAsync(
        PageRequest page, string? status, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var submissions = InstructorSubmissionAccess.Query(db, _currentUserService.UserId).AsNoTracking();
        submissions = status switch
        {
            "submitted" => submissions.Where(s => s.Grade == null),
            "graded" => submissions.Where(s => s.Grade != null),
            _ => submissions
        };

        var rows = await submissions.OrderByDescending(s => s.SubmittedOn).ThenByDescending(s => s.Id)
            .Skip((page.PageNumber - 1) * page.PageSize)
            .Take(page.PageSize)
            .Select(s => new InstructorRow(s.Id, s.UserId, s.User.FirstName, s.User.LastName,
                s.Assignment.Activity.Module.CourseId, s.Assignment.Activity.Module.Course.Title,
                s.Assignment.Activity.ModuleId, s.Assignment.ActivityId, s.AssignmentId,
                s.Assignment.Activity.Title, s.SubmittedOn!.Value, s.Grade != null))
            .ToListAsync(ct);

        return new(page.PageNumber, page.PageSize, await submissions.CountAsync(ct), rows.ConvertAll(ToInstructorSummary));
    }

    public async Task<InstructorSubmissionDetail?> GetInstructorDetailAsync(long submissionId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var instructorId = _currentUserService.UserId;
        var detail = await InstructorSubmissionAccess.Query(db, instructorId).AsNoTracking()
            .Where(s => s.Id == submissionId)
            .Select(s => new
            {
                Row = new InstructorRow(s.Id, s.UserId, s.User.FirstName, s.User.LastName,
                    s.Assignment.Activity.Module.CourseId, s.Assignment.Activity.Module.Course.Title,
                    s.Assignment.Activity.ModuleId, s.Assignment.ActivityId, s.AssignmentId,
                    s.Assignment.Activity.Title, s.SubmittedOn!.Value, s.Grade != null),
                s.SubmissionText,
                Score = s.Grade == null ? (decimal?)null : s.Grade.Score,
                Feedback = s.Grade == null ? null : s.Grade.FeedbackText,
                Files = s.Files.Where(f => !f.File.IsDeleted && f.File.UserId == s.UserId)
                    .OrderBy(f => f.OrderIndex).ThenBy(f => f.Id)
                    .Select(f => new { f.FileId, f.File.OriginalFileName, f.File.ContentType, f.File.SizeInBytes })
                    .ToArray()
            }).SingleOrDefaultAsync(ct);

        return detail is null ? null : new InstructorSubmissionDetail(ToInstructorSummary(detail.Row),
            detail.SubmissionText, detail.Score, detail.Feedback, detail.Files.Select(f =>
                new InstructorSubmissionFile(_sqidsEncoder.Encode(f.FileId), f.OriginalFileName, f.ContentType, f.SizeInBytes)).ToArray());
    }

    private record InstructorRow(long Id, long StudentId, string FirstName, string LastName, long CourseId,
        string CourseTitle, long ModuleId, long ActivityId, long AssignmentId, string AssignmentTitle,
        DateTime SubmittedOn, bool IsGraded);

    private InstructorSubmissionSummary ToInstructorSummary(InstructorRow row) => new(
        _sqidsEncoder.Encode(row.Id), _sqidsEncoder.Encode(row.StudentId), $"{row.FirstName} {row.LastName}",
        _sqidsEncoder.Encode(row.CourseId), row.CourseTitle, _sqidsEncoder.Encode(row.ModuleId),
        _sqidsEncoder.Encode(row.ActivityId), _sqidsEncoder.Encode(row.AssignmentId), row.AssignmentTitle,
        row.SubmittedOn, row.IsGraded ? "graded" : "submitted");

    // NOTE: Probably don't need this?
    // public async Task<SubmissionDetailResponse?> GetByUserIdAsync(long activityId, long userId, CancellationToken ct = default)
    // {
    //     using var db = await _dbFactory.CreateDbContextAsync(ct);
    //     return await db.AssignmentSubmissions
    //         .AsNoTracking()
    //         .Where(s => s.AssignmentId == activityId && s.UserId == userId)
    //         .Select(s => _mapper.Map<SubmissionDetailResponse>(s))
    //         .FirstOrDefaultAsync(ct);
    // }

    public async Task<PaginatedResponse<SubmissionResponse>> GetGradedAsync(long activityId, PageRequest page, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var submissions = db.AssignmentSubmissions
            .AsNoTracking()
            .Where(s => s.AssignmentId == activityId && s.Grade != null)
            .Select(s => _mapper.Map<SubmissionResponse>(s));

        var list = await submissions
        .Skip((page.PageNumber - 1) * page.PageSize)
        .Take(page.PageSize)
        .ToListAsync(ct);

        return new PaginatedResponse<SubmissionResponse>(
            page.PageNumber,
            page.PageSize,
            await submissions.CountAsync(ct),
            list);
    }

    public async Task<PaginatedResponse<SubmissionResponse>> GetUngradedAsync(long activityId, PageRequest page, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var submissions = db.AssignmentSubmissions
            .AsNoTracking()
            .Where(s => s.AssignmentId == activityId && s.Grade == null)
            .Select(s => _mapper.Map<SubmissionResponse>(s));

        var list = await submissions
        .Skip((page.PageNumber - 1) * page.PageSize)
        .Take(page.PageSize)
        .ToListAsync(ct);

        return new PaginatedResponse<SubmissionResponse>(
            page.PageNumber,
            page.PageSize,
            await submissions.CountAsync(ct),
            list);
    }

    public async Task<Result<SubmissionDetailResponse>> SubmitAsync(long activityId, SubmissionRequest request, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var userId = _currentUserService.UserId;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await LockSubmissionAsync(db, activityId, userId, ct);
        var assignment = await GetStudentAssignmentAsync(db, activityId, ct);
        if (assignment is null)
            return Result<SubmissionDetailResponse>.Failure(ResultError.NotFound, "Assignment not found");

        var availabilityError = ValidateAvailability(assignment);
        if (availabilityError is not null)
            return Result<SubmissionDetailResponse>.Failure(ResultError.Validation, availabilityError);

        var submission = await db.AssignmentSubmissions
            .Include(s => s.Grade)
            .FirstOrDefaultAsync(s => s.AssignmentId == assignment.Id && s.UserId == userId, ct);

        if (submission?.SubmittedOn is not null)
        {
            return Result<SubmissionDetailResponse>.Success(
                await LoadSubmissionDetailAsync(db, assignment, submission, userId, ct));
        }

        var text = request.SubmissionText?.Trim();
        var textError = ValidateSubmissionText(assignment, text);
        if (textError is not null)
            return Result<SubmissionDetailResponse>.Failure(ResultError.Validation, textError);

        var fileCount = submission is null
            ? 0
            : await LiveFiles(db, submission.Id, userId).CountAsync(ct);

        if ((assignment.SubmissionType is SubmissionType.File or SubmissionType.Both) && fileCount == 0 && string.IsNullOrWhiteSpace(text))
            return Result<SubmissionDetailResponse>.Failure(ResultError.Validation, "Add at least one file or text response before submitting.");

        submission ??= AddDraft(db, assignment.Id, userId);
        submission.SubmissionText = text;
        submission.SubmittedOn = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var detail = await LoadSubmissionDetailAsync(db, assignment, submission, userId, ct);
        await transaction.CommitAsync(ct);
        return Result.Success(detail);
    }

    public async Task<Result<AssignmentFileResponse>> UploadFileAsync(
        long activityId,
        IFormFile file,
        CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var userId = _currentUserService.UserId;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await LockSubmissionAsync(db, activityId, userId, ct);

        var assignment = await GetStudentAssignmentAsync(db, activityId, ct);
        if (assignment is null)
            return Result<AssignmentFileResponse>.Failure(ResultError.NotFound, "Assignment not found");

        var submission = await db.AssignmentSubmissions
            .FirstOrDefaultAsync(s => s.AssignmentId == assignment.Id && s.UserId == userId, ct);

        if (submission?.SubmittedOn is not null)
            return Result<AssignmentFileResponse>.Failure(ResultError.Validation, "This assignment has already been submitted.");

        var fileCount = submission is null ? 0 : await LiveFiles(db, submission.Id, userId).CountAsync(ct);
        if (ValidateAttachment(assignment, file, fileCount) is { } validationError)
            return Result<AssignmentFileResponse>.Failure(ResultError.Validation, validationError);

        var staged = await _fileService.StageAssignmentFileAsync(file, userId, ct);
        if (!staged.IsSuccess)
            return Result<AssignmentFileResponse>.Failure(SubmissionErrors.Upload);

        var asset = staged.Value!;
        var commitStarted = false;
        try
        {
            // Copying the bytes may take time. Recheck the live access and time window before saving.
            var latest = await StudentAssignmentAccess.Query(db, userId).AsNoTracking()
                .FirstOrDefaultAsync(a => a.ActivityId == activityId && a.Id == assignment.Id, ct);
            if (latest is null)
                return Result<AssignmentFileResponse>.Failure(ResultError.NotFound, "Assignment not found");
            if (ValidateAttachment(latest, file, fileCount) is { } lateError)
                return Result<AssignmentFileResponse>.Failure(ResultError.Validation, lateError);

            db.AssignmentFiles.Add(new AssignmentFile
            {
                Submission = submission ?? AddDraft(db, assignment.Id, userId),
                File = asset,
                OrderIndex = fileCount
            });
            await db.SaveChangesAsync(ct);
            var response = new AssignmentFileResponse(_sqidsEncoder.Encode(activityId), _mapper.Map<FileResponse>(asset));
            ct.ThrowIfCancellationRequested();
            commitStarted = true;
            await transaction.CommitAsync(CancellationToken.None);
            return Result.Success(response);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !commitStarted)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (ex is PostgresException postgres && postgres.SqlState.StartsWith("23", StringComparison.Ordinal))
                commitStarted = false; // The server explicitly rejected the write or commit.
            _logger.LogError(ex, "Failed to persist an assignment attachment for activity {ActivityId}.", activityId);
            return Result<AssignmentFileResponse>.Failure(SubmissionErrors.Internal);
        }
        finally
        {
            // After a failed commit acknowledgment the database may already reference the file.
            if (!commitStarted)
                _fileService.RemoveStoredFile(asset);
        }
    }

    public async Task<bool> RemoveAsync(long activityId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var userId = _currentUserService.UserId;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await LockSubmissionAsync(db, activityId, userId, ct);

        var assignment = await GetStudentAssignmentAsync(db, activityId, ct);
        if (assignment is null)
            return false;

        // Preserve the existing removal window and restriction on graded work.
        var currentDate = DateTime.Now;
        if (assignment.OpenDate is not null && currentDate < assignment.OpenDate ||
            assignment.CloseDate is not null && currentDate > assignment.CloseDate)
            return false;

        var submission = await db.AssignmentSubmissions.Include(s => s.Grade).FirstOrDefaultAsync(
            s => s.AssignmentId == assignment.Id && s.UserId == userId, ct);
        if (submission is null || submission.Grade is not null)
            return false;

        var links = await db.AssignmentFiles.Where(f => f.SubmissionId == submission.Id).ToListAsync(ct);
        var fileIds = links.Select(f => f.FileId).ToArray();
        var files = await db.FileAssets.Where(f => fileIds.Contains(f.Id) && f.UserId == userId &&
            !db.AssignmentFiles.Any(link => link.FileId == f.Id && link.SubmissionId != submission.Id)).ToListAsync(ct);
        db.AssignmentFiles.RemoveRange(links);
        db.FileAssets.RemoveRange(files);
        db.AssignmentSubmissions.Remove(submission);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        foreach (var file in files)
            _fileService.RemoveStoredFile(file);

        return true;
    }

    public async Task<List<SubmissionResponse>> GetStudentPendingAsync(
        int count,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var currentUserId = _currentUserService.UserId;

        var assignmentIds = await _dashboardService.GetStudentActivityIdsAsync(db, ActivityType.Assignment, currentUserId, ct);
        var submissions = db.AssignmentSubmissions
            .AsNoTracking()
            .OrderByDescending(s => s.UpdatedAt)
            .Where(s => s.UserId == currentUserId && assignmentIds.Contains(s.AssignmentId));

        if (count > 0) // TODO: implement validation (count cannot be too high)
            submissions = submissions.Take(count);

        return await submissions
            .Select(s => _mapper.Map<SubmissionResponse>(s))
            .ToListAsync(ct);
    }

    // Lock before reading submission state, including when no draft row exists yet.
    private static Task LockSubmissionAsync(AppDbContext db, long activityId, long userId, CancellationToken ct)
    {
        var key = FormattableString.Invariant($"vp-lms:assignment:{activityId}:{userId}");
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    private static AssignmentSubmission AddDraft(AppDbContext db, long assignmentId, long userId)
    {
        var submission = new AssignmentSubmission
        {
            AssignmentId = assignmentId,
            UserId = userId,
            SubmissionText = null,
            SubmittedOn = null
        };
        db.AssignmentSubmissions.Add(submission);
        return submission;
    }

    private async Task<Assignment?> GetStudentAssignmentAsync(
        AppDbContext db,
        long activityId,
        CancellationToken ct)
    {
        return await StudentAssignmentAccess.Query(db, _currentUserService.UserId)
            .FirstOrDefaultAsync(a => a.ActivityId == activityId, ct);
    }

    private static string? ValidateAvailability(Assignment assignment)
    {
        var now = DateTime.UtcNow;
        if (assignment.OpenDate is not null && now < assignment.OpenDate)
            return "This assignment is not available yet.";
        if (assignment.CloseDate is not null && now >= assignment.CloseDate)
            return "This assignment is closed for submissions.";
        return null;
    }

    private static string? ValidateSubmissionText(Assignment assignment, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return assignment.SubmissionType == SubmissionType.Text ? "A text response is required." : null;
        if (assignment.SubmissionType == SubmissionType.File)
            return "This assignment accepts files only.";

        var length = text?.Length ?? 0;
        if (assignment.MinTextLength is not null && length < assignment.MinTextLength)
            return $"The text response must be at least {assignment.MinTextLength} characters.";
        if (assignment.MaxTextLength is not null && length > assignment.MaxTextLength)
            return $"The text response must be at most {assignment.MaxTextLength} characters.";

        return null;
    }

    private static string? ValidateAttachment(Assignment assignment, IFormFile file, int fileCount)
    {
        if (ValidateAvailability(assignment) is { } error)
            return error;
        if (assignment.SubmissionType == SubmissionType.Text)
            return "Assignment does not accept files.";

        var extension = Path.GetExtension(file.FileName);
        if (assignment.AllowedExtensions is { } allowed && !allowed.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return $"File extension {extension} is not allowed. Allowed types: {string.Join(", ", allowed)}.";
        if (file.Length > ByteSize.FromKiloBytes(assignment.MaxFileSizeKb).Bytes)
            return $"File is too large. The limit is {assignment.MaxFileSizeKb} KB per file.";
        if (fileCount >= assignment.MaxFileCount)
            return $"File count exceeded (max is {assignment.MaxFileCount}).";
        return null;
    }

    private async Task<SubmissionDetailResponse> LoadSubmissionDetailAsync(
        AppDbContext db,
        Assignment assignment,
        AssignmentSubmission submission,
        long userId,
        CancellationToken ct)
    {
        var files = await LiveFiles(db, submission.Id, userId)
            .AsNoTracking()
            .OrderBy(f => f.OrderIndex).ThenBy(f => f.Id)
            .Select(f => _mapper.Map<FileResponse>(f.File))
            .ToArrayAsync(ct);

        return CreateSubmissionDetail(assignment, userId, submission, files);
    }

    private static IQueryable<AssignmentFile> LiveFiles(AppDbContext db, long submissionId, long userId) =>
        db.AssignmentFiles.Where(link => link.SubmissionId == submissionId &&
            db.FileAssets.Any(file => file.Id == link.FileId && file.UserId == userId));

    private SubmissionDetailResponse CreateSubmissionDetail(
        Assignment assignment,
        long userId,
        AssignmentSubmission? submission,
        FileResponse[] files) => new(
            _sqidsEncoder.Encode(assignment.Id),
            _sqidsEncoder.Encode(userId),
            submission?.SubmissionText,
            submission?.SubmittedOn,
            submission?.Grade is not null
                ? "graded"
                : submission?.SubmittedOn is not null
                    ? "submitted"
                    : "not-submitted",
            submission?.Grade?.Score,
            submission?.Grade?.FeedbackText,
            files);
}
