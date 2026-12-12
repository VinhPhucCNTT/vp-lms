using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Api.Core.Types;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class LoginFeedbackTests(WorkspaceApiFactory api)
{
    [Fact]
    public async Task CredentialFailuresShareOneResponseWithoutIssuingAToken()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        await using var db = await api.OpenDbAsync();
        await db.Users.Where(user => user.Id == data.Unenrolled.Id)
            .ExecuteUpdateAsync(users => users.SetProperty(user => user.IsActive, false));

        using var client = api.CreateClient();
        foreach (var input in new[]
        {
            new LoginRequest(data.Student.Email, "incorrect"),
            new LoginRequest($"missing-{Guid.NewGuid():N}@example.test", WorkspaceData.Password),
            new LoginRequest(data.Unenrolled.Email, WorkspaceData.Password)
        })
        {
            using var response = await client.PostAsJsonAsync("/api/auth/login", input);
            await AssertFailureAsync(response, "auth.invalid_credentials", "Invalid email or password.");
        }
    }

    [Fact]
    public async Task MissingFieldsAreValidationFailures()
    {
        using var client = api.CreateClient();
        foreach (var input in new object[]
        {
            new { }, new { email = "user@example.test" }, new { password = "example" }
        })
        {
            using var response = await client.PostAsJsonAsync("/api/auth/login", input);
            await AssertFailureAsync(response, "auth.required_fields", "Email and password are required.");
        }
    }

    [Fact]
    public async Task ActiveUsersKeepTheirRolesAndCanUseTheirIssuedTokens()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var admin = await data.AddAdminAsync();
        foreach (var user in new[] { data.Student, data.Owner, admin })
        {
            using var client = api.CreateClient();
            using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email, WorkspaceData.Password));
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            var payload = Assert.IsType<LoginResponse>(await login.Content.ReadFromJsonAsync<LoginResponse>());
            Assert.Equal(user.Role, payload.Role);
            Assert.True(payload.IsActive);
            client.DefaultRequestHeaders.Authorization = new("Bearer", payload.Token);
            using var session = await client.GetAsync("/api/auth");
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        }
    }

    private static async Task AssertFailureAsync(HttpResponseMessage response, string code, string message)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
        Assert.Equal(message, body.RootElement.GetProperty("message").GetString());
        Assert.False(body.RootElement.TryGetProperty("token", out _));
    }
}
