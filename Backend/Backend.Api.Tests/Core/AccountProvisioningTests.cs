using System.Security.Cryptography;
using System.Text.Json;
using AutoMapper;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Types;
using Backend.Api.Core.Validators;
using Backend.Api.Services.Users;
using Backend.Persistence.Entities.Users;
using Isopoh.Cryptography.Argon2;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Api.Tests.Core;

public class AccountProvisioningTests
{
    private static readonly AccountCredentials Valid = new("synthetic@example.test", "Synthetic", "Example", "  contraseña 東京 🌱  ");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void IdentityIsTrimmedAndPasswordIsPreservedExactly()
    {
        var details = (Valid with { Email = "  Synthetic@example.test ", FirstName = " Synthetic ", LastName = "Example  " }).TrimIdentity();
        Assert.True(new AccountCredentialsValidator().Validate(details).IsValid);
        var user = AccountProvisioning.NewUser(details, UserRoles.Student);
        Assert.Equal("Synthetic@example.test", user.Email);
        Assert.Equal("Synthetic", user.FirstName);
        Assert.Equal("Example", user.LastName);
        Assert.True(Argon2.Verify(user.PasswordHash, Valid.Password));
        Assert.False(Argon2.Verify(user.PasswordHash, Valid.Password!.Trim()));
    }

    [Fact]
    public void ValidatesRequiredFieldsAndRejectsMalformedAndReservedIdentityValues()
    {
        var validator = new AccountCredentialsValidator();
        foreach (var input in new[]
        {
            Valid with { Email = null }, Valid with { Email = "  " }, Valid with { Email = "missing-domain@test" },
            Valid with { Email = "dev.instructor@vp-lms.local" }, Valid with { Email = "DEV.STUDENT2@vp-lms.local" },
            Valid with { FirstName = null }, Valid with { FirstName = "  " }, Valid with { FirstName = "a\0b" },
            Valid with { LastName = null }, Valid with { LastName = "  " }, Valid with { LastName = "a\0b" },
            Valid with { Password = null }, Valid with { Password = "" }, Valid with { Password = new string(' ', 24) },
            Valid with { Password = Valid.Password + "\0" }, Valid with { Password = Valid.Password + "\n" },
            Valid with { Password = Valid.Password + "\uD800" },
        })
            Assert.False(validator.Validate(input.TrimIdentity()).IsValid);
    }

    [Theory]
    [InlineData(14, false)]
    [InlineData(15, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void PasswordLengthCountsUnicodeScalars(int length, bool expected)
    {
        var password = string.Concat(Enumerable.Repeat("🌱", length));
        Assert.Equal(expected, new AccountCredentialsValidator().Validate(Valid with { Password = password }).IsValid);
    }

    [Fact]
    public void RespectsDatabaseCompatibleLengths()
    {
        var validator = new AccountCredentialsValidator();
        var email = new string('a', 64) + "@" + string.Join(".", Enumerable.Repeat(new string('b', 60), 3)) + ".example";
        Assert.Equal(255, email.Length);
        Assert.True(validator.Validate(Valid with { Email = email, FirstName = new string('名', 100), LastName = new string('名', 100) }).IsValid);
        Assert.False(validator.Validate(Valid with { Email = email + "x" }).IsValid);
        Assert.False(validator.Validate(Valid with { FirstName = new string('名', 101) }).IsValid);
        Assert.False(validator.Validate(Valid with { LastName = new string('名', 101) }).IsValid);
    }

    [Theory]
    [InlineData("{}", null)]
    [InlineData("""{"role":null}""", null)]
    [InlineData("""{"role":"Admin"}""", null)]
    [InlineData("""{"role":"1"}""", null)]
    [InlineData("""{"role":"Unknown"}""", null)]
    [InlineData("""{"role":"student"}""", null)]
    [InlineData("""{"role":"Student"}""", UserRoles.Student)]
    [InlineData("""{"role":"Instructor"}""", UserRoles.Instructor)]
    public void RoleRequiresAnExplicitAllowedString(string json, UserRoles? expected)
    {
        var request = JsonSerializer.Deserialize<UserCreateRequest>(json, Json)!;
        Assert.Equal(expected, AccountProvisioning.ResolveCreatableRole(request.Role));
    }

    [Theory]
    [InlineData("""{"role":0}""")]
    [InlineData("""{"role":1}""")]
    [InlineData("""{"role":2}""")]
    [InlineData("""{"role":99}""")]
    [InlineData("""{"role":{}}""")]
    [InlineData("""{"role":""")]
    public void RejectsNonStringAndMalformedRoleJson(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UserCreateRequest>(json, Json));

    [Fact]
    public async Task InvalidBootstrapInputIsRefusedBeforeUsingDatabase()
    {
        var result = await AccountProvisioning.CreateInitialAdminAsync(null!, Valid with { Email = "dev.student@vp-lms.local" });
        Assert.Equal("user.invalid_account", result.Error?.Code);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("                                 ", false)]
    [InlineData("1234567890123456789012345678901", false)]
    [InlineData("12345678901234567890123456789012", true)]
    [InlineData("東京東京東京東京東京東京", true)]
    public void SigningSecretLengthUsesUtf8Bytes(string? value, bool valid)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Jwt:Key"] = value }).Build();
        if (valid)
            Assert.True(JwtSigningKey.FromConfiguration(config).KeySize >= 256);
        else
            Assert.Throws<InvalidOperationException>(() => JwtSigningKey.FromConfiguration(config));
    }

    [Fact]
    public async Task HostRegistersAdminOnlyPolicyAndMapsOnlySafeAccountFields()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Jwt:Key"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) }));
        });
        using var scope = factory.Services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = Assert.IsType<AuthorizationPolicy>(await provider.GetPolicyAsync("IsAdmin"));
        var role = Assert.Single(policy.Requirements.OfType<RolesAuthorizationRequirement>());
        Assert.Equal(["Admin"], role.AllowedRoles);
        Assert.Contains(policy.Requirements, requirement => requirement is DenyAnonymousAuthorizationRequirement);

        var entity = new User { Id = 42, Email = "safe@example.test", FirstName = "Safe", LastName = "Example",
            Role = UserRoles.Instructor, PasswordHash = "test-only-marker", IsActive = true };
        var response = scope.ServiceProvider.GetRequiredService<IMapper>().Map<UserResponse>(entity);
        using var json = JsonSerializer.SerializeToDocument(response, Json);
        Assert.Equal(new[] { "avatarFileId", "createdAt", "email", "firstName", "id", "lastName", "role" },
            json.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(1, json.RootElement.GetProperty("role").GetInt32());
        Assert.NotEmpty(response.Id);
    }
}
