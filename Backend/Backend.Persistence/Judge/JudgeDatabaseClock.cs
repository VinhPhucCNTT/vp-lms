namespace Backend.Persistence.Judge;

internal static class JudgeDatabaseClock
{
    public static DateTime UtcNow() => throw new InvalidOperationException("This function requires PostgreSQL.");
    public static int Utf8Bytes(string value) => throw new InvalidOperationException("This function requires PostgreSQL.");
}
