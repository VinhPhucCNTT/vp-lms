using System.Data;
using AutoMapper;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Core.Validators;
using Backend.Api.Services.Common;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assignments;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Backend.Api.Services.Submissions;

public interface IAssignmentGradeService
{
    public Task<AssignmentGradeResponse?> GetGradeAsync(long submissionId, CancellationToken ct = default);

    public Task<PaginatedResponse<AssignmentGradeResponse>?> GetAssignmentGradesAsync(long activityId, PageRequest page, CancellationToken ct = default);

    public Task<PaginatedResponse<AssignmentGradeResponse>?> GetInstructorGradedAsync(PageRequest page, CancellationToken ct = default);

    public Task<PaginatedResponse<AssignmentGradeResponse>?> GetStudentSelfGradesAsync(PageRequest page, CancellationToken ct = default);

    public Task<PaginatedResponse<AssignmentGradeResponse>?> GetStudentGradesAsync(long activityId, long studentUserId, PageRequest page, CancellationToken ct = default);

    public Task<Result<AssignmentGradeResponse>> GradeAsync(long submissionId, AssignmentGradeRequest request, CancellationToken ct);

    public Task<Result<AssignmentGradeResponse>> UpdateAsync(long submissionId, AssignmentGradeRequest request, CancellationToken ct);

    public Task<bool> RemoveAsync(long submissionId);
}

public class AssignmentGradeService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUserService,
    IMapper mapper) : IAssignmentGradeService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory = dbFactory;
    private readonly CurrentUserService _currentUserService = currentUserService;
    private readonly IMapper _mapper = mapper;

    public async Task<AssignmentGradeResponse?> GetGradeAsync(long submissionId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.AssignmentGrades
            .AsNoTracking()
            .Where(g => g.SubmissionId == submissionId)
            .Select(g => _mapper.Map<AssignmentGradeResponse>(g))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<PaginatedResponse<AssignmentGradeResponse>?> GetAssignmentGradesAsync(long activityId, PageRequest page, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await GetGradesAsync(db, page, g => g.Submission.AssignmentId == activityId, ct);
    }

    public async Task<PaginatedResponse<AssignmentGradeResponse>?> GetInstructorGradedAsync(PageRequest page, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var currentUserId = _currentUserService.UserId;
        return await GetGradesAsync(db, page, g => g.GraderId == currentUserId, ct);
    }

    public async Task<PaginatedResponse<AssignmentGradeResponse>?> GetStudentSelfGradesAsync(PageRequest page, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var currentUserId = _currentUserService.UserId;
        return await GetGradesAsync(db, page, g => g.Submission.UserId == currentUserId, ct);
    }

    public async Task<PaginatedResponse<AssignmentGradeResponse>?> GetStudentGradesAsync(long activityId, long studentUserId, PageRequest page, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await GetGradesAsync(db, page, g => g.Submission.AssignmentId == activityId && g.Submission.UserId == studentUserId, ct);
    }

    public Task<Result<AssignmentGradeResponse>> GradeAsync(
        long submissionId, AssignmentGradeRequest request, CancellationToken ct) =>
        SaveAsync(submissionId, request, create: true, ct);

    public Task<Result<AssignmentGradeResponse>> UpdateAsync(
        long submissionId, AssignmentGradeRequest request, CancellationToken ct) =>
        SaveAsync(submissionId, request, create: false, ct);

    private async Task<Result<AssignmentGradeResponse>> SaveAsync(
        long submissionId, AssignmentGradeRequest request, bool create, CancellationToken ct)
    {
        if (AssignmentGradeValidation.Validate(request, out var score) is { } validationError)
            return Result<AssignmentGradeResponse>.Failure(validationError);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var instructorId = _currentUserService.UserId;
        var eligible = InstructorSubmissionAccess.Query(db, instructorId).Where(s => s.Id == submissionId);
        var target = await eligible.Select(s => new { s.Assignment.ActivityId, s.UserId }).SingleOrDefaultAsync(ct);
        if (target is null)
            return SubmissionUnavailable();

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await AssignmentSubmissionLock.AcquireAsync(db, target.ActivityId, target.UserId, ct);

        var submission = await eligible.Include(s => s.Grade).SingleOrDefaultAsync(
            s => s.Assignment.ActivityId == target.ActivityId && s.UserId == target.UserId, ct);
        if (submission is null)
            return SubmissionUnavailable();

        var grade = submission.Grade;
        if (create)
        {
            if (grade is not null)
                return GradeAlreadyExists();

            grade = new AssignmentGrade { SubmissionId = submission.Id, GraderId = instructorId };
            db.AssignmentGrades.Add(grade);
        }
        else if (grade is null)
        {
            return Result<AssignmentGradeResponse>.Failure(ResultError.NotFound, "No live grade exists for this submission.");
        }

        grade.Score = score;
        grade.FeedbackText = string.IsNullOrEmpty(request.FeedbackText) ? null : request.FeedbackText;
        try
        {
            await db.SaveChangesAsync(ct);
            var response = _mapper.Map<AssignmentGradeResponse>(grade);
            await transaction.CommitAsync(ct);
            return Result.Success(response);
        }
        catch (DbUpdateException ex) when (create && ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "ix_assignment_grades_submission_id"
        })
        {
            return GradeAlreadyExists();
        }
    }

    private static Result<AssignmentGradeResponse> SubmissionUnavailable() =>
        Result<AssignmentGradeResponse>.Failure(ResultError.NotFound, "Submission is unavailable.");

    private static Result<AssignmentGradeResponse> GradeAlreadyExists() =>
        Result<AssignmentGradeResponse>.Failure(ResultError.Conflict, "This submission already has a grade.");

    public async Task<bool> RemoveAsync(long submissionId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var grade = await db.AssignmentGrades.FirstOrDefaultAsync(x => x.SubmissionId == submissionId);
        if (grade is null)
            return false;

        db.AssignmentGrades.Remove(grade);
        await db.SaveChangesAsync();
        return true;
    }

    private async Task<PaginatedResponse<AssignmentGradeResponse>?> GetGradesAsync(
        AppDbContext db,
        PageRequest page,
        System.Linq.Expressions.Expression<Func<AssignmentGrade, bool>> predicate,
        CancellationToken ct = default)
    {
        var grades = db.AssignmentGrades
            .AsNoTracking()
            .Where(predicate)
            .Select(g => _mapper.Map<AssignmentGradeResponse>(g));

        var list = await grades
        .Skip((page.PageNumber - 1) * page.PageSize)
        .Take(page.PageSize)
        .ToListAsync(ct);

        return new PaginatedResponse<AssignmentGradeResponse>(
            page.PageNumber,
            page.PageSize,
            await grades.CountAsync(ct),
            list);
    }
}
