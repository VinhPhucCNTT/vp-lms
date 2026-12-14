using Backend.Persistence.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Persistence.Judge;

public static class JudgeDatabaseClock
{
    public static Task<DateTime> ReadUtcAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<DateTime>($"""SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);

    public static DateTime UtcNow() => throw new InvalidOperationException("This function requires PostgreSQL.");
    public static int Utf8Bytes(string value) => throw new InvalidOperationException("This function requires PostgreSQL.");
}
