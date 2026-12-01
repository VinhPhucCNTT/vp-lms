using Backend.Persistence.Data;
using Backend.Persistence.Entities.Content;
using Isopoh.Cryptography.Argon2;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Services.Assessments;

public static class AssessmentPassword
{
    internal const string RateLimitPolicy = "AssessmentPassword";
    private const int MemoryKiB = 65536;
    private const int Iterations = 3;
    private const int Parallelism = 1;
    private static readonly string Parameters = $"m={MemoryKiB},t={Iterations},p={Parallelism}";

    public static bool IsConfigured(Assessment assessment) =>
        assessment.AccessPasswordHash is not null || !string.IsNullOrEmpty(assessment.AccessPassword);

    public static string? Hash(string? password) => string.IsNullOrEmpty(password) ? null :
        Argon2.Hash(password, timeCost: Iterations, memoryCost: MemoryKiB,
            parallelism: Parallelism, type: Argon2Type.HybridAddressing);

    public static bool Verify(string? encoded, string? password)
    {
        if (string.IsNullOrEmpty(password) || encoded is null || encoded.Length > 256 ||
            encoded.Split('$') is not ["", "argon2id", "v=19", var parameters, { Length: > 0 }, { Length: > 0 }] ||
            parameters != Parameters)
            return false;

        // Check the cost parameters before asking the library to allocate memory for a stored hash.
        try
        {
            return Argon2.Verify(encoded, password);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static async Task<int> ConvertLegacyAsync(IDbContextFactory<AppDbContext> factory, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize conversion runs and password writes. Student reads still see the previously committed state.
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE assessments IN SHARE ROW EXCLUSIVE MODE", ct);
        var legacy = await db.Assessments.IgnoreQueryFilters().Where(a => a.AccessPassword != null).ToListAsync(ct);
        foreach (var assessment in legacy)
        {
            ct.ThrowIfCancellationRequested();
            assessment.AccessPasswordHash = Hash(assessment.AccessPassword);
            assessment.AccessPassword = null;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return legacy.Count;
    }
}
