using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assignments;
using Backend.Persistence.Entities.Courses;

namespace Backend.Api.Core.Authorization;

internal static class InstructorSubmissionAccess
{
    internal static IQueryable<AssignmentSubmission> Query(AppDbContext db, long instructorId) =>
        db.AssignmentSubmissions.Where(submission =>
            !submission.IsDeleted && submission.SubmittedOn != null && !submission.User.IsDeleted &&
            !submission.Assignment.IsDeleted &&
            !submission.Assignment.Activity.IsDeleted &&
            submission.Assignment.Activity.Type == ActivityType.Assignment &&
            !submission.Assignment.Activity.Module.IsDeleted &&
            !submission.Assignment.Activity.Module.Course.IsDeleted &&
            submission.Assignment.Activity.Module.Course.InstructorId == instructorId);

    internal static IQueryable<AssignmentFile> Files(AppDbContext db, long instructorId) =>
        from attachment in db.AssignmentFiles
        join submission in Query(db, instructorId) on attachment.SubmissionId equals submission.Id
        where !attachment.File.IsDeleted && attachment.File.UserId == submission.UserId
        select attachment;
}
