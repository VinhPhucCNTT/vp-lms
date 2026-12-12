using Backend.Api.Core.Common;
using Backend.Api.Core.Validators;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Users;
using Isopoh.Cryptography.Argon2;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Backend.Api.Services.Users;

internal static class AccountProvisioning
{
    internal static readonly Error DuplicateEmail = new("user.duplicate_email", "An account already uses this email address.");
    internal static readonly Error AdminExists = new("user.admin_exists", "An administrator record already exists.");
    internal static readonly Error MigrationRequired = new("user.migration_required", "Apply the existing database migrations before provisioning.");

    internal static UserRoles? ResolveCreatableRole(string? role) => role switch
    {
        nameof(UserRoles.Student) => UserRoles.Student,
        nameof(UserRoles.Instructor) => UserRoles.Instructor,
        _ => null
    };

    internal static User NewUser(AccountCredentials details, UserRoles role) => new()
    {
        Email = details.Email!,
        FirstName = details.FirstName!,
        LastName = details.LastName!,
        PasswordHash = Argon2.Hash(details.Password!),
        Role = role,
        IsActive = true
    };

    internal static Task<bool> EmailExistsAsync(AppDbContext db, string email, CancellationToken ct) =>
        db.Users.IgnoreQueryFilters().AnyAsync(user => user.Email == email, ct);

    internal static bool IsDuplicateEmail(DbUpdateException error) => error.InnerException is PostgresException
    {
        SqlState: PostgresErrorCodes.UniqueViolation,
        ConstraintName: "ix_users_email"
    };

    internal static async Task<Result> CreateInitialAdminAsync(
        IDbContextFactory<AppDbContext> factory, AccountCredentials input, CancellationToken ct = default)
    {
        var details = input.TrimIdentity();
        var validation = new AccountCredentialsValidator().Validate(details);
        if (!validation.IsValid)
            return Result.Failure(new Error("user.invalid_account", validation.Errors[0].ErrorMessage));

        await using var db = await factory.CreateDbContextAsync(ct);
        if ((await db.Database.GetPendingMigrationsAsync(ct)).Any())
            return Result.Failure(MigrationRequired);

        // The default READ COMMITTED isolation gives the check a fresh snapshot after taking the lock.
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"vp-lms:initial-administrator"}, 0))", ct);

        if (await db.Users.IgnoreQueryFilters().AnyAsync(user => user.Role == UserRoles.Admin, ct))
            return Result.Failure(AdminExists);
        if (await EmailExistsAsync(db, details.Email!, ct))
            return Result.Failure(DuplicateEmail);

        db.Users.Add(NewUser(details, UserRoles.Admin));
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result.Success();
        }
        catch (DbUpdateException error) when (IsDuplicateEmail(error))
        {
            return Result.Failure(DuplicateEmail);
        }
    }
}
