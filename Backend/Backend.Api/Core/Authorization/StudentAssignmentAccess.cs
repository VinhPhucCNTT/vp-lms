using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;

namespace Backend.Api.Core.Authorization;

internal static class StudentAssignmentAccess
{
    internal static IQueryable<Assignment> Query(AppDbContext db, long userId) =>
        db.Assignments
            .Where(a => !a.IsDeleted && a.Activity.Type == ActivityType.Assignment)
            .Where(a => a.Activity.IsPublished && !a.Activity.IsDeleted &&
                a.Activity.Module.IsPublished && !a.Activity.Module.IsDeleted &&
                a.Activity.Module.Course.IsPublished && !a.Activity.Module.Course.IsDeleted)
            .Where(a => db.Enrollments.Any(e =>
                e.CourseId == a.Activity.Module.CourseId && e.UserId == userId && !e.IsDeleted));
}
