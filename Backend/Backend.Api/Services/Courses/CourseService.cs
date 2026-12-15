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

public interface ICourseService
{
    public Task<Course?> GetFromModuleAsync(long moduleId, CancellationToken ct = default);

    public Task<CourseDetailResponse?> GetDtoAsync(long courseId, CancellationToken ct = default);

    public Task<PaginatedResponse<StudentCourseResponse>> GetStudentCoursesAsync(PageRequest page, CancellationToken ct = default);

    public Task<PaginatedResponse<InstructorCourseResponse>> GetInstructorCoursesAsync(PageRequest page, bool? isPublished, string? title, CancellationToken ct = default);

    public Task<CourseSetResponse?> GetOwnedCourseAsync(long courseId, CancellationToken ct = default);

    public Task<ExploreCourseResponse> GetExploreAsync(CancellationToken ct = default);

    public Task<PaginatedResponse<CourseDetailResponse>> QueryCoursesAsync(CourseQueryRequest query, CancellationToken ct = default);

    public Task<CourseSetResponse> CreateCourseAsync(string title, string? description, long? departmentId, CancellationToken ct = default);

    public Task<CourseSetResponse?> UpdateCourseAsync(long courseId, CoursePatchRequest request, CancellationToken ct = default);

    public Task<CourseSetResponse?> SetCoursePublishStatusAsync(long courseId, bool value, CancellationToken ct = default);

    public Task<List<CourseRecentResponse>> GetRecentAsync(int count, CancellationToken ct = default);
}

public class CourseService(
    IDbContextFactory<AppDbContext> dbFactory,
    CurrentUserService currentUserService,
    IMapper mapper,
    SqidsEncoder<long> sqidsEncoder,
    ICourseAuthorization courseAuthorization) : ICourseService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory = dbFactory;
    private readonly CurrentUserService _currentUserService = currentUserService;
    private readonly IMapper _mapper = mapper;
    private readonly SqidsEncoder<long> _sqidsEncoder = sqidsEncoder;

    public async Task<Course?> GetFromModuleAsync(long moduleId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.CourseModules
            .Where(m => m.Id == moduleId)
            .Select(m => m.Course)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<CourseDetailResponse?> GetDtoAsync(long courseId, CancellationToken ct = default)
    {
        if (await courseAuthorization.GetReadAccessAsync(courseId, ct) is null)
            return null;

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var course = await ProjectCourseDetails(db.Courses.AsNoTracking()
            .Where(c => c.Id == courseId))
            .FirstOrDefaultAsync(ct);
        if (course is null)
            return null;

        await SetRecentCourseAsync(db, course.Id, _currentUserService.UserId, ct);

        return ToCourseDetailResponse(course);
    }

    public async Task<PaginatedResponse<StudentCourseResponse>> GetStudentCoursesAsync(PageRequest page, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var currentUserId = _currentUserService.UserId;

        var courses = db.Courses
            .AsNoTracking()
            .Where(c => db.Enrollments
                .Where(e => e.UserId == currentUserId)
                .Select(e => e.CourseId)
                .Contains(c.Id));

        var list = await ProjectCourseDetails(courses
            .OrderByDescending(c => c.IsPublished)
            .ThenBy(c => c.IsPublished ? c.Title : "")
            .ThenBy(c => c.Id)
            .Skip((page.PageNumber - 1) * page.PageSize)
            .Take(page.PageSize))
        .ToListAsync(ct);

        List<StudentCourseResponse> results = [];
        foreach (var c in list)
        {
            var item = c.IsPublished
                ? new StudentCourseResponse(ToCourseDetailResponse(c),
                    await ActivityService.GetCourseProgressAsync(db, c.Id, currentUserId, ct))
                : new StudentCourseResponse(null, null, new UnavailableCourse(_sqidsEncoder.Encode(c.Id)));

            results.Add(item);
        }

        return new PaginatedResponse<StudentCourseResponse>(
            page.PageNumber,
            page.PageSize,
            await courses.CountAsync(ct),
            results);
    }

    public async Task<PaginatedResponse<InstructorCourseResponse>> GetInstructorCoursesAsync(
        PageRequest page, bool? isPublished, string? title, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var courses = db.Courses.AsNoTracking().Where(c => c.InstructorId == _currentUserService.UserId);
        if (isPublished is bool publication)
            courses = courses.Where(c => c.IsPublished == publication);
        if (!string.IsNullOrEmpty(title))
        {
            var escaped = title.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            courses = courses.Where(c => EF.Functions.ILike(c.Title, "%" + escaped + "%", "\\"));
        }

        var list = await ProjectCourseDetails(courses
            .OrderBy(c => c.Title).ThenBy(c => c.Id)
            .Skip((page.PageNumber - 1) * page.PageSize)
            .Take(page.PageSize))
            .ToListAsync(ct);

        return new PaginatedResponse<InstructorCourseResponse>(
            page.PageNumber,
            page.PageSize,
            await courses.CountAsync(ct),
            list.ConvertAll(c => new InstructorCourseResponse(ToCourseDetailResponse(c), c.IsPublished)));
    }

    public async Task<CourseSetResponse?> GetOwnedCourseAsync(long courseId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var course = await OwnedCourse(db, courseId).AsNoTracking().Include(c => c.Department).SingleOrDefaultAsync(ct);
        return course is null ? null : ToCourseSetResponse(course);
    }

    public async Task<ExploreCourseResponse> GetExploreAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var publishedCourses = db.Courses
            .AsNoTracking()
            .Where(c => c.IsPublished);

        var featuredCourses = (await ProjectCourseDetails(publishedCourses
                .OrderByDescending(c => c.Title)
                .Take(10))
            .ToListAsync(ct))
        .ConvertAll(ToCourseDetailResponse);

        var departmentCourses = await ProjectCourseDetails(publishedCourses.Where(c => c.DepartmentId != null)).ToListAsync(ct);
        var coursesByDepartment = departmentCourses
            .GroupBy(c => c.DepartmentName!)
            .ToDictionary(group => group.Key, group => group.Select(ToCourseDetailResponse).ToList());

        var recentlyUpdated = (await ProjectCourseDetails(publishedCourses
                .OrderByDescending(c => c.UpdatedAt)
                .Take(10))
            .ToListAsync(ct))
        .ConvertAll(ToCourseDetailResponse);

        var withoutDepartment = (await ProjectCourseDetails(publishedCourses
                .Where(c => c.DepartmentId == null)
                .OrderBy(c => c.Title).ThenBy(c => c.Id))
            .ToListAsync(ct))
            .ConvertAll(ToCourseDetailResponse);

        return new ExploreCourseResponse(featuredCourses, coursesByDepartment, recentlyUpdated, withoutDepartment);
    }

    public async Task<PaginatedResponse<CourseDetailResponse>> QueryCoursesAsync(CourseQueryRequest query, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var courses = db.Courses.AsNoTracking().Where(c => c.IsPublished);

        if (!string.IsNullOrEmpty(query.Title))
            courses = courses.Where(c => c.Title.Contains(query.Title, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(query.InstructorFirstName))
            courses = courses.Where(c => c.Instructor.FirstName.Contains(query.InstructorFirstName, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(query.InstructorLastName))
            courses = courses.Where(c => c.Instructor.LastName.Contains(query.InstructorLastName, StringComparison.OrdinalIgnoreCase));

        if (query.EnrollmentOpen != null)
            courses = courses.Where(c => c.EnrollmentOpen == query.EnrollmentOpen);

        var list = await courses
            .OrderBy(c => c.Id)
            .Skip((query.PageNumber - 1) * query.PageSize)
            .Take(query.PageSize)
            .Include(c => c.Instructor)
            .Include(c => c.Department)
            .Select(c => _mapper.Map<CourseDetailResponse>(c))
            .ToListAsync(ct);

        return new PaginatedResponse<CourseDetailResponse>(
                query.PageNumber,
                query.PageSize,
                await courses.CountAsync(ct),
                list);
    }

    public async Task<CourseSetResponse> CreateCourseAsync(string title, string? description, long? departmentId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var course = new Course
        {
            InstructorId = _currentUserService.UserId,
            Title = title,
            Description = description ?? "",
            DepartmentId = departmentId,
            IsPublished = false,
            EnrollmentOpen = false
        };
        db.Courses.Add(course);
        await db.SaveChangesAsync(ct);
        return (await GetOwnedCourseAsync(course.Id, ct))!;
    }

    public async Task<CourseSetResponse?> UpdateCourseAsync(
        long courseId, CoursePatchRequest request, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var course = await OwnedCourse(db, courseId).SingleOrDefaultAsync(ct);
        if (course is null)
            return null;

        var entry = db.Entry(course);
        if (request.Title is not null)
        {
            course.Title = request.Title;
            entry.Property(c => c.Title).IsModified = true;
        }
        if (request.Description is not null)
        {
            course.Description = request.Description;
            entry.Property(c => c.Description).IsModified = true;
        }
        if (request.Department.Supplied)
        {
            course.DepartmentId = request.Department.Id;
            entry.Property(c => c.DepartmentId).IsModified = true;
        }
        if (request.EnrollmentOpen is bool enrollmentOpen)
        {
            course.EnrollmentOpen = enrollmentOpen;
            entry.Property(c => c.EnrollmentOpen).IsModified = true;
        }
        await db.SaveChangesAsync(ct);
        return await GetOwnedCourseAsync(courseId, ct);
    }

    public async Task<CourseSetResponse?> SetCoursePublishStatusAsync(long courseId, bool value, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var updated = await OwnedCourse(db, courseId)
            .ExecuteUpdateAsync(course => course
                .SetProperty(c => c.UpdatedAt, c => c.IsPublished == value ? c.UpdatedAt : DateTime.UtcNow)
                .SetProperty(c => c.IsPublished, value), ct);
        return updated == 0 ? null : await GetOwnedCourseAsync(courseId, ct);
    }

    private IQueryable<Course> OwnedCourse(AppDbContext db, long courseId) =>
        db.Courses.Where(c => c.Id == courseId && c.InstructorId == _currentUserService.UserId);

    private CourseSetResponse ToCourseSetResponse(Course course) =>
        _mapper.Map<CourseSetResponse>(course);

    public async Task<List<CourseRecentResponse>> GetRecentAsync(int count, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var currentUserId = _currentUserService.UserId;

        var records = db.RecentCourses
            .AsNoTracking()
            .OrderByDescending(r => r.LastAccessedAt)
            .Where(r => r.UserId == currentUserId)
            .Select(r => _mapper.Map<CourseRecentResponse>(r));

        if (count > 0)
            records = records.Take(count);

        return await records.ToListAsync(ct);
    }

    private async Task SetRecentCourseAsync(AppDbContext db, long courseId, long userId, CancellationToken ct = default)
    {
        var recent = await db.RecentCourses.FirstOrDefaultAsync(r => r.CourseId == courseId && r.UserId == userId, ct);

        if (recent is null)
        {
            recent = new RecentCourse
            {
                UserId = userId,
                CourseId = courseId,

                LastAccessedAt = DateTime.UtcNow
            };

            db.RecentCourses.Add(recent);
        }
        else
        {
            recent.LastAccessedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        return;
    }

    private static IQueryable<CourseDetailRow> ProjectCourseDetails(IQueryable<Course> courses)
        => courses.Select(c => new CourseDetailRow(
            c.Id,
            c.InstructorId,
            c.Instructor.FirstName,
            c.Instructor.LastName,
            c.BackgroundFileId,
            c.Title,
            c.Description,
            c.Enrollments.Count,
            c.EnrollmentOpen,
            c.IsPublished,
            c.DepartmentId,
            c.Department == null ? null : c.Department.Name));

    private CourseDetailResponse ToCourseDetailResponse(CourseDetailRow course)
        => new(
            _sqidsEncoder.Encode(course.Id),
            _sqidsEncoder.Encode(course.InstructorId),
            course.InstructorFirstName,
            course.InstructorLastName,
            course.BackgroundFileId is long backgroundFileId
                ? _sqidsEncoder.Encode(backgroundFileId)
                : null,
            course.Title,
            course.Description,
            course.EnrollmentCount,
            course.EnrollmentOpen)
        {
            Department = course.DepartmentId is long departmentId
                ? new DepartmentSummary(_sqidsEncoder.Encode(departmentId), course.DepartmentName!)
                : null
        };

    private sealed record CourseDetailRow(
        long Id,
        long InstructorId,
        string InstructorFirstName,
        string InstructorLastName,
        long? BackgroundFileId,
        string Title,
        string? Description,
        int EnrollmentCount,
        bool EnrollmentOpen,
        bool IsPublished,
        long? DepartmentId,
        string? DepartmentName);
}
