using Backend.Persistence.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Services.Content;

internal static class CodingProblemLock
{
    internal static Task AcquireAsync(AppDbContext db, long activityId, bool shared, CancellationToken ct)
    {
        // This prefix is separate from activity append and per-student locks. Assessments use the two-int key space.
        var key = FormattableString.Invariant($"vp-lms:coding-problem:{activityId}");
        return shared
            ? db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))", ct)
            : db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }
}
