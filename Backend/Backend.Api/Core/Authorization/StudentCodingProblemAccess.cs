using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Users;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Core.Authorization;

internal static class StudentCodingProblemAccess
{
    public static IQueryable<CodingProblem> Query(AppDbContext db, long studentId) => db.CodingProblems
        .AsNoTracking()
        .Where(problem => !problem.IsDeleted && problem.Activity.Type == ActivityType.Problem &&
            problem.Activity.IsPublished && !problem.Activity.IsDeleted &&
            problem.Activity.Module.IsPublished && !problem.Activity.Module.IsDeleted &&
            problem.Activity.Module.Course.IsPublished && !problem.Activity.Module.Course.IsDeleted)
        .Where(problem => db.Enrollments.Any(enrollment =>
            enrollment.CourseId == problem.Activity.Module.CourseId && enrollment.UserId == studentId &&
            enrollment.Role == EnrollmentRole.Student && !enrollment.IsDeleted &&
            enrollment.User.IsActive && enrollment.User.Role == UserRoles.Student));
}
