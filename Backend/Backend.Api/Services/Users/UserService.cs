using System.Data;
using AutoMapper;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Core.Validators;
using Backend.Api.Services.Common;
using Backend.Api.Services.Content;
using Backend.Api.Services.Development;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Users;
using Isopoh.Cryptography.Argon2;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Sqids;

namespace Backend.Api.Services.Users;

public interface IUserService
{
    public Task<UserResponse?> GetUserByIdAsync(long userId, CancellationToken ct = default);

    public Task<UserStatResponse?> GetUserStatAsync(long userId, CancellationToken ct = default);

    public Task<PaginatedResponse<UserDirectoryRow>> GetDirectoryAsync(UserDirectoryRequest query, CancellationToken ct);

    public Task<Result<UserResponse>> CreateUserAsync(UserCreateRequest dto, CancellationToken ct = default);

    public Task<Result<UserResponse>> UpdateUserAsync(long userId, UserPatchRequest dto, CancellationToken ct = default);

    public Task<Result<UserResponse>> UpdateSelfAsync(UserPatchRequest dto, CancellationToken ct = default);

    public Task<bool> DeleteUserAsync(long userId, CancellationToken ct = default);

    public Task<bool> IsUserActiveAsync(long userId, CancellationToken ct = default);

    public Task<bool> DeactivateUserAsync(long userId, CancellationToken ct = default);

    public Task<bool> ActivateUserAsync(long userId, CancellationToken ct = default);
}

public class UserService(
    IFileService fileService,
    IDbContextFactory<AppDbContext> dbFactory,
    DbContextOptions<AppDbContext> dbOptions,
    IValidator<AccountCredentials> accountValidator,
    CurrentUserService currentUserService,
    IMapper mapper,
    ILogger<UserService> logger,
    SqidsEncoder<long> sqids) : IUserService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory = dbFactory;
    private readonly IMapper _mapper = mapper;
    private readonly IFileService _fileService = fileService;
    private readonly ILogger<UserService> _logger = logger;

    private readonly CurrentUserService _currentUserService = currentUserService;

    public async Task<UserResponse?> GetUserByIdAsync(long userId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId && u.IsActive)
            .Select(u => _mapper.Map<UserResponse>(u))
            .FirstOrDefaultAsync(cancellationToken: ct);
    }

    public async Task<UserStatResponse?> GetUserStatAsync(long userId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.FindAsync([userId], cancellationToken: ct);
        if (user is null)
            return null;

        return new UserStatResponse(
            user.CreatedAt,

            await db.Courses
                .AsNoTracking()
                .Where(c => c.InstructorId == userId)
                .CountAsync(cancellationToken: ct),

            await db.Enrollments
                .AsNoTracking()
                .Where(e => e.UserId == userId)
                .CountAsync(cancellationToken: ct)
        );
    }

    public async Task<PaginatedResponse<UserDirectoryRow>> GetDirectoryAsync(UserDirectoryRequest query, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var users = db.Users.AsNoTracking().Where(u => !u.IsDeleted);
        if (query.Role is { } role)
            users = users.Where(u => u.Role == role);
        if (query.IsActive is { } active)
            users = users.Where(u => u.IsActive == active);
        if (query.Search is { } search)
        {
            var escaped = search.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
            var pattern = "%" + escaped + "%";
            users = users.Where(u => EF.Functions.ILike(u.FirstName, pattern, @"\") ||
                EF.Functions.ILike(u.LastName, pattern, @"\") ||
                EF.Functions.ILike(u.FirstName + " " + u.LastName, pattern, @"\") ||
                EF.Functions.ILike(u.Email, pattern, @"\"));
        }

        var (pageNumber, pageSize) = query.Page;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var total = await users.CountAsync(ct);
        var page = await users
            .OrderByDescending(u => u.CreatedAt)
            .ThenByDescending(u => u.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email, u.Role, u.IsActive, u.CreatedAt })
            .ToListAsync(ct);
        await transaction.CommitAsync(ct);

        return new PaginatedResponse<UserDirectoryRow>(pageNumber, pageSize, total,
            page.ConvertAll(u => new UserDirectoryRow(sqids.Encode(u.Id), u.FirstName, u.LastName,
                u.Email, u.Role.ToString(), u.IsActive, u.CreatedAt)));
    }

    public async Task<Result<UserResponse>> CreateUserAsync(UserCreateRequest dto, CancellationToken ct = default)
    {
        var role = AccountProvisioning.ResolveCreatableRole(dto.Role);
        if (role is null)
            return Result.Failure<UserResponse>("user.invalid_role", "Select Student or Instructor.");

        var details = new AccountCredentials(dto.Email, dto.FirstName, dto.LastName, dto.Password).TrimIdentity();
        var validation = await accountValidator.ValidateAsync(details, ct);
        if (!validation.IsValid)
            return Result.Failure<UserResponse>("user.invalid_account", validation.Errors[0].ErrorMessage);

        // Keep provider errors and sensitive values out of provisioning logs, including failed inserts.
        var options = new DbContextOptionsBuilder<AppDbContext>(dbOptions)
            .UseLoggerFactory(NullLoggerFactory.Instance)
            .EnableSensitiveDataLogging(false)
            .Options;
        await using var db = new AppDbContext(options);
        try
        {
            if (await AccountProvisioning.EmailExistsAsync(db, details.Email!, ct))
                return Result.Failure<UserResponse>(AccountProvisioning.DuplicateEmail);

            var user = AccountProvisioning.NewUser(details, role.Value);
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
            return Result.Success(_mapper.Map<UserResponse>(user));
        }
        catch (DbUpdateException error) when (AccountProvisioning.IsDuplicateEmail(error))
        {
            return Result.Failure<UserResponse>(AccountProvisioning.DuplicateEmail);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            _logger.LogError("Could not confirm account provisioning.");
            return Result.Failure<UserResponse>("user.creation_unconfirmed", "Could not confirm account creation.");
        }
    }

    public async Task<Result<UserResponse>> UpdateUserAsync(long userId, UserPatchRequest dto, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.Where(u => u.IsActive).FirstOrDefaultAsync(u => u.Id == userId, cancellationToken: ct);
        if (user == null)
            return Result<UserResponse>.Failure(UserErrors.NotFound);

        if (dto.Password is not null)
            user.PasswordHash = Argon2.Hash(dto.Password);

        if (dto.Email is not null)
        user.Email = dto.Email;

        if (dto.FirstName is not null)
        user.FirstName = dto.FirstName;

        if (dto.LastName is not null)
        user.LastName = dto.LastName;

        if (dto.AvatarFile is not null)
        {
            var result = await SaveAvatarAsync(dto.AvatarFile, ct);
            if (!result.IsSuccess)
                return Result<UserResponse>.Failure(UserErrors.Upload);

            user.AvatarFileId = result.Value;
        }

        // user.IsActive = true;

        db.Users.Update(user);
        await db.SaveChangesAsync(ct);
        return Result.Success(_mapper.Map<UserResponse>(user));
    }

    public async Task<Result<UserResponse>> UpdateSelfAsync(UserPatchRequest dto, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var currentUserId = _currentUserService.UserId;
        var user = await db.Users.Where(u => u.IsActive).FirstOrDefaultAsync(u => u.Id == currentUserId, cancellationToken: ct);
        if (user == null)
            return Result<UserResponse>.Failure(UserErrors.NotFound);

        if (dto.Email is not null && dto.Email != user.Email && DevelopmentDataSeeder.IsFixtureEmail(dto.Email))
            return Result.Failure<UserResponse>("user.reserved_email", "This email is reserved for a development fixture.");

        if (dto.Password is not null)
            user.PasswordHash = Argon2.Hash(dto.Password);

        if (dto.Email is not null)
        user.Email = dto.Email;

        if (dto.FirstName is not null)
        user.FirstName = dto.FirstName;

        if (dto.LastName is not null)
        user.LastName = dto.LastName;

        if (dto.AvatarFile is not null)
        {
            var result = await SaveAvatarAsync(dto.AvatarFile, ct);
            if (!result.IsSuccess)
                return Result<UserResponse>.Failure(UserErrors.Upload);

            user.AvatarFileId = result.Value;
        }

        // user.IsActive = true;

        db.Users.Update(user);
        await db.SaveChangesAsync(ct);
        return Result.Success(_mapper.Map<UserResponse>(user));
    }

    public async Task<bool> DeleteUserAsync(long userId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken: ct);
        if (user == null) return false;

        AnonymizeUser(user);
        db.Users.Update(user);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> IsUserActiveAsync(long userId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken: ct);
        return user?.IsActive == true;
    }

    public async Task<bool> DeactivateUserAsync(long userId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.Where(u => u.IsActive).FirstOrDefaultAsync(u => u.Id == userId, cancellationToken: ct);
        if (user == null) return false;

        user.IsActive = false;
        db.Users.Update(user);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ActivateUserAsync(long userId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var user = await db.Users.Where(u => !u.IsActive).FirstOrDefaultAsync(u => u.Id == userId, cancellationToken: ct);
        if (user == null) return false;

        user.IsActive = true;
        db.Users.Update(user);
        await db.SaveChangesAsync(ct);
        return true;
    }

    static private void AnonymizeUser(User user)
    {
        var anonymizeId = Guid.NewGuid().ToString("N");

        user.Email = $"deleted-{anonymizeId}@removed.com";
        user.PasswordHash = "";
        user.FirstName = "[[DELETED USER]]";
        user.LastName = "";
        user.IsActive = false;
        user.AvatarFileId = null;

        user.IsDeleted = true;
        user.DeletedAt = DateTime.UtcNow;
    }

    private async Task<Result<long>> SaveAvatarAsync(IFormFile avatarFile, CancellationToken ct = default)
    {
        await using var stream = avatarFile.OpenReadStream();
        var result = await _fileService.UploadAsync(
            stream,
            avatarFile.FileName,
            avatarFile.ContentType,
            _currentUserService.UserId,
            FileCategory.Avatar,
            ct);
        if (!result.IsSuccess)
        {
            _logger.LogError("UploadAsync failed.");
            return Result<long>.Failure(UserErrors.Upload);
        }

        return Result.Success(result.Value);
    }
}
