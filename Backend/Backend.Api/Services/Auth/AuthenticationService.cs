using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Backend.Api.Core.Types;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Users;
using Isopoh.Cryptography.Argon2;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Sqids;

namespace Backend.Api.Services.Auth;

public interface IAuthenticationService
{
    public Task<LoginResponse?> LoginAsync(LoginRequest dto, CancellationToken ct = default);
}

public class AuthenticationService(
    IConfiguration config,
    IDbContextFactory<AppDbContext> contextFactory,
    SqidsEncoder<long> sqidsEncoder,
    SymmetricSecurityKey signingKey) : IAuthenticationService
{
    private readonly IConfiguration _config = config;
    private readonly IDbContextFactory<AppDbContext> _contextFactory = contextFactory;

    public SqidsEncoder<long> _sqidsEncoder = sqidsEncoder;

    public async
        Task<LoginResponse?>
        LoginAsync(
            LoginRequest dto,
            CancellationToken ct = default)
    {
        await using var dbContext = await _contextFactory.CreateDbContextAsync(ct);

        var user = await dbContext.Users.FirstOrDefaultAsync(u => u.Email == dto.Email, ct);
        if (user is null)
            return null;

        if (!Argon2.Verify(user.PasswordHash, dto.Password) || !user.IsActive)
            return null;

        var encodedFileId = user.AvatarFileId is long id
            ? _sqidsEncoder.Encode(id)
            : null;

        return new LoginResponse(
                user.Email,
                GenerateToken(user),
                user.FirstName,
                user.LastName,
                encodedFileId,
                user.IsActive,
                user.Role);
    }

    private string GenerateToken(User user)
    {
        var jwtSettings = _config.GetSection("Jwt");
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(ClaimTypes.Role, user.Role.ToString())
        };

        var creds = new SigningCredentials(
            signingKey, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: jwtSettings["Issuer"],
            audience: jwtSettings["Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(
                double.Parse(jwtSettings["DurationInMinutes"]!)),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
