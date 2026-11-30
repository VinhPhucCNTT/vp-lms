using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;

namespace Backend.Api.Core.Authorization;

internal static class StudentAssessmentAccess
{
    public static IQueryable<Assessment> Query(AppDbContext db, long studentId) => db.Assessments
        .Where(a => !a.IsDeleted && a.Activity.Type == ActivityType.Assessment)
        .Where(a => a.Activity.IsPublished && !a.Activity.IsDeleted &&
            a.Activity.Module.IsPublished && !a.Activity.Module.IsDeleted &&
            a.Activity.Module.Course.IsPublished && !a.Activity.Module.Course.IsDeleted)
        .Where(a => db.Enrollments.Any(e => e.CourseId == a.Activity.Module.CourseId &&
            e.UserId == studentId && !e.IsDeleted));
}
