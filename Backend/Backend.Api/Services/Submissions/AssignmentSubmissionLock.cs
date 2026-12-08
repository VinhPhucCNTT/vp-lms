using Backend.Persistence.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Services.Submissions;

internal static class AssignmentSubmissionLock
{
    // Acquire inside the transaction before reading submission state, even when no draft exists yet.
    internal static Task AcquireAsync(AppDbContext db, long activityId, long studentId, CancellationToken ct)
    {
        var key = FormattableString.Invariant($"vp-lms:assignment:{activityId}:{studentId}");
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }
}
