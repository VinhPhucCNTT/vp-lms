using Backend.Persistence.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Services.Assessments;

internal static class AssessmentSettingsLock
{
    // PostgreSQL's two-integer key space is separate from the bigint space used by all other app locks.
    // Reserve it for assessment authoring, splitting the activity ID losslessly into its two halves.
    internal static Task AcquireAsync(AppDbContext db, long activityId, bool shared, CancellationToken ct)
    {
        var high = (int)(activityId >> 32);
        var low = unchecked((int)activityId);
        return shared
            ? db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({high}, {low})", ct)
            : db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({high}, {low})", ct);
    }
}
