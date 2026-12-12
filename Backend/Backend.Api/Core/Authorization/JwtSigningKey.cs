using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Backend.Api.Core.Authorization;

internal static class JwtSigningKey
{
    internal static SymmetricSecurityKey FromConfiguration(IConfiguration configuration)
    {
        var secret = configuration["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Configure Jwt:Key with at least 32 bytes of UTF-8 key material before starting the API.");

        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
    }
}
