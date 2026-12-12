using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Api.Core.Validators;
using Backend.Api.Services.Development;
using Backend.Api.Services.Users;
using Backend.Persistence.Entities.Users;
using Isopoh.Cryptography.Argon2;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class AccountProvisioningApiTests(WorkspaceApiFactory api)
{
    private const string Route = "/api/user";
    private const string Password = "  passphrase café 🌱  ";

    [Theory]
    [InlineData(UserRoles.Student, "/api/dashboard/student", "/api/dashboard/instructor")]
    [InlineData(UserRoles.Instructor, "/api/dashboard/instructor", "/api/dashboard/student")]
    public async Task AdminCreatesActiveAccountsThatSignInWithTheirExactPassword(
        UserRoles role, string allowed, string forbidden)
    {
        await using var users = new Accounts(api);
        var adminUser = await users.AddAsync("admin", UserRoles.Admin);
        using var admin = await api.LoginAsync(adminUser.Email, Password);
        var email = users.Email("Created");
        using var response = await PostAsync(admin, await CsrfAsync(admin), new
        {
            email = $" {email} ", firstName = " Example ", lastName = " User ", password = Password, role = role.ToString(),
            id = adminUser.Id, isActive = false, isDeleted = true, passwordHash = "ignored", deletedAt = DateTime.UtcNow
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "avatarFileId", "createdAt", "email", "firstName", "id", "lastName", "role" },
            json.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        var receipt = (await response.Content.ReadFromJsonAsync<UserResponse>())!;
        Assert.Equal($"{Route}/{receipt.Id}", response.Headers.Location!.ToString());

        await using var db = await api.OpenDbAsync();
        var saved = await db.Users.IgnoreQueryFilters().SingleAsync(user => user.Email == email);
        Assert.Equal(api.Encode(saved.Id), receipt.Id);
        Assert.Equal(email, receipt.Email);
        Assert.Equal("Example", saved.FirstName);
        Assert.Equal("User", saved.LastName);
        Assert.Equal(role, saved.Role);
        Assert.Equal(role, receipt.Role);
        Assert.True(saved.IsActive);
        Assert.False(saved.IsDeleted);
        Assert.Null(saved.DeletedAt);
        Assert.Null(saved.AvatarFileId);
        Assert.NotEqual(adminUser.Id, saved.Id);
        Assert.NotEqual(Password, saved.PasswordHash);
        Assert.True(Argon2.Verify(saved.PasswordHash, Password));

        using var client = await api.LoginAsync(email, Password);
        await ExpectAsync(client.GetAsync(allowed), HttpStatusCode.OK);
        await ExpectAsync(client.GetAsync(forbidden), HttpStatusCode.Forbidden);
        await ExpectAsync(client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Password.Trim())), HttpStatusCode.BadRequest);
        await ExpectAsync(client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email.ToLowerInvariant(), Password)), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RoleAndAntiforgeryChecksRejectAllUnauthorizedWrites()
    {
        await using var users = new Accounts(api);
        var adminUser = await users.AddAsync("admin", UserRoles.Admin);
        var studentUser = await users.AddAsync("student", UserRoles.Student);
        var instructorUser = await users.AddAsync("instructor", UserRoles.Instructor);
        using var admin = await api.LoginAsync(adminUser.Email, Password);
        using var student = await api.LoginAsync(studentUser.Email, Password);
        using var instructor = await api.LoginAsync(instructorUser.Email, Password);
        using var anonymous = api.CreateClient();
        using var noCookie = await api.LoginAsync(adminUser.Email, Password);
        var adminToken = await CsrfAsync(admin);
        var studentToken = await CsrfAsync(student);
        var email = users.Email("denied");
        var request = NewAccount(email);

        await ExpectAsync(PostAsync(anonymous, null, request), HttpStatusCode.Unauthorized);
        await ExpectAsync(PostAsync(student, studentToken, request), HttpStatusCode.Forbidden);
        await ExpectAsync(PostAsync(instructor, await CsrfAsync(instructor), request), HttpStatusCode.Forbidden);
        foreach (var (client, token) in new[] { (admin, (string?)null), (noCookie, adminToken), (admin, studentToken) })
        {
            using var response = await PostAsync(client, token, request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("antiforgery.invalid", json.RootElement.GetProperty("code").GetString());
        }
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.Users.IgnoreQueryFilters().AnyAsync(user => user.Email == email));
    }

    [Fact]
    public async Task RejectsInvalidRequestsWithoutSideEffects()
    {
        await using var users = new Accounts(api);
        var adminUser = await users.AddAsync("admin", UserRoles.Admin);
        using var admin = await api.LoginAsync(adminUser.Email, Password);
        var token = await CsrfAsync(admin);
        var email = users.Email("invalid");
        var request = NewAccount(email);
        foreach (var role in new object?[] { null, "Admin", "99", "student", 0, 1, 2, 99, new { value = "Student" } })
            await ExpectAsync(PostAsync(admin, token, new { request.Email, request.FirstName, request.LastName, request.Password, role }),
                HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(admin, token, new { request.Email, request.FirstName, request.LastName, request.Password }), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(admin, token, request with { FirstName = " " }), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(admin, token, request with { Password = "too short" }), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(admin, token, request with { LastName = "A\0B" }), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(admin, token, request with { Password = new string('p', 9 * 1024) }),
            HttpStatusCode.RequestEntityTooLarge);
        await ExpectAsync(PostAsync(admin, token, request with { Email = DevelopmentDataSeeder.OtherInstructorEmail }), HttpStatusCode.BadRequest);
        using var malformed = new HttpRequestMessage(HttpMethod.Post, Route) { Content = new StringContent("{", Encoding.UTF8, "application/json") };
        malformed.Headers.Add("X-CSRF-TOKEN", token);
        await ExpectAsync(admin.SendAsync(malformed), HttpStatusCode.BadRequest);
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.Users.IgnoreQueryFilters().AnyAsync(user => user.Email == email));
    }

    [Fact]
    public async Task EmailUniquenessHandlesConcurrentCreatesAndIncludesDeletedRows()
    {
        await using var users = new Accounts(api);
        var adminUser = await users.AddAsync("admin", UserRoles.Admin);
        using var first = await api.LoginAsync(adminUser.Email, Password);
        using var second = await api.LoginAsync(adminUser.Email, Password);
        var firstToken = await CsrfAsync(first);
        var secondToken = await CsrfAsync(second);
        var request = NewAccount(users.Email("MixedCase"));
        var responses = await Task.WhenAll(PostAsync(first, firstToken, request), PostAsync(second, secondToken, request));
        using var reply1 = responses[0];
        using var reply2 = responses[1];
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        await ExpectAsync(PostAsync(first, firstToken, request with { Email = $" {request.Email} " }), HttpStatusCode.Conflict);
        await ExpectAsync(PostAsync(first, firstToken, request with { Email = request.Email!.ToLowerInvariant() }), HttpStatusCode.Created);
        var deleted = await users.AddAsync("deleted", UserRoles.Student, deleted: true);
        await ExpectAsync(PostAsync(first, firstToken, request with { Email = deleted.Email }), HttpStatusCode.Conflict);
        await using var db = await api.OpenDbAsync();
        Assert.Equal(1, await db.Users.IgnoreQueryFilters().CountAsync(user => user.Email == request.Email));
        Assert.Equal(1, await db.Users.IgnoreQueryFilters().CountAsync(user => user.Email == deleted.Email));
    }

    [Fact]
    public async Task LegacyRoutesAreUnavailableAndSelfUpdateCannotTargetAnotherUser()
    {
        await using var users = new Accounts(api);
        var adminUser = await users.AddAsync("admin", UserRoles.Admin);
        var studentUser = await users.AddAsync("student", UserRoles.Student);
        using var student = await api.LoginAsync(studentUser.Email, Password);
        using var anonymous = api.CreateClient();
        var adminUrl = $"{Route}/{api.Encode(adminUser.Id)}";
        var selfUrl = $"{Route}/{api.Encode(studentUser.Id)}";
        await ExpectAsync(anonymous.PostAsJsonAsync("/api/auth/register", NewAccount(users.Email("legacy"))), HttpStatusCode.NotFound);
        await ExpectAsync(anonymous.GetAsync("/api/dev/users"), HttpStatusCode.NotFound);
        using var query = await student.GetAsync("/api/user/query");
        Assert.False(query.IsSuccessStatusCode);
        await ExpectAsync(student.GetAsync(adminUrl), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(adminUrl + "/stat"), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(adminUrl + "/check"), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(selfUrl), HttpStatusCode.OK);
        await ExpectAsync(student.GetAsync(selfUrl + "/stat"), HttpStatusCode.OK);
        await ExpectAsync(student.GetAsync(selfUrl + "/check"), HttpStatusCode.OK);

        var token = await CsrfAsync(student);
        await ExpectAsync(PatchAsync(student, adminUrl, token, ("password", "fixture-change")), HttpStatusCode.MethodNotAllowed);
        await ExpectAsync(student.DeleteAsync(adminUrl), HttpStatusCode.MethodNotAllowed);
        await ExpectAsync(student.PostAsync(adminUrl + "/activate", null), HttpStatusCode.NotFound);
        await ExpectAsync(student.PostAsync(adminUrl + "/deactivate", null), HttpStatusCode.NotFound);
        using var reserved = await PatchAsync(student, Route, token, ("email", DevelopmentDataSeeder.InstructorEmail));
        Assert.Equal(HttpStatusCode.BadRequest, reserved.StatusCode);
        using var reservedError = JsonDocument.Parse(await reserved.Content.ReadAsStringAsync());
        Assert.Equal("user.reserved_email", reservedError.RootElement.GetProperty("code").GetString());
        await ExpectAsync(PatchAsync(student, Route, token, ("firstName", "Self")), HttpStatusCode.OK);
        using var overpost = await PatchAsync(student, Route, token, ("firstName", "Self"),
            ("id", api.Encode(adminUser.Id)), ("role", "Admin"), ("isActive", "false"),
            ("isDeleted", "true"), ("passwordHash", "ignored"));
        Assert.True(overpost.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest, $"Received {overpost.StatusCode}.");
        await using var db = await api.OpenDbAsync();
        var self = await db.Users.IgnoreQueryFilters().SingleAsync(user => user.Id == studentUser.Id);
        var admin = await db.Users.IgnoreQueryFilters().SingleAsync(user => user.Id == adminUser.Id);
        Assert.Equal("Self", self.FirstName);
        Assert.Equal(studentUser.Email, self.Email);
        Assert.Equal(UserRoles.Student, self.Role);
        Assert.True(self.IsActive);
        Assert.False(self.IsDeleted);
        Assert.Equal(studentUser.PasswordHash, self.PasswordHash);
        Assert.Equal(adminUser.FirstName, admin.FirstName);
        Assert.Equal(adminUser.PasswordHash, admin.PasswordHash);
        Assert.False(await db.Users.IgnoreQueryFilters().AnyAsync(user => user.Email == users.Email("legacy")));
    }

    [Fact]
    public async Task TokenWithWrongSigningKeyIsRejected()
    {
        await using var users = new Accounts(api);
        var admin = await users.AddAsync("admin", UserRoles.Admin);
        using var client = api.CreateClient();
        var wrongKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var jwt = new JwtSecurityToken("vp-lms-integration", "vp-lms-integration",
            [new Claim(JwtRegisteredClaimNames.Sub, admin.Id.ToString()), new Claim(ClaimTypes.Role, "Admin")],
            expires: DateTime.UtcNow.AddMinutes(1), signingCredentials: new SigningCredentials(wrongKey, SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
        await ExpectAsync(client.GetAsync("/api/auth"), HttpStatusCode.Unauthorized);
        await ExpectAsync(PostAsync(client, null, NewAccount(users.Email("wrong-key"))), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task BootstrapSerializesConcurrentCommandsAndAccountSurvivesRepeatDevelopmentSeeding()
    {
        await using var users = new Accounts(api);
        var first = Credentials(users.Email("first"));
        var second = Credentials(users.Email("second"));
        var results = await Task.WhenAll(
            AccountProvisioning.CreateInitialAdminAsync(api.DbFactory, first),
            AccountProvisioning.CreateInitialAdminAsync(api.DbFactory, second));
        Assert.Single(results, result => result.IsSuccess);
        Assert.Single(results, result => result.Error?.Code == "user.admin_exists");
        var email = results[0].IsSuccess ? first.Email! : second.Email!;
        var repeated = await AccountProvisioning.CreateInitialAdminAsync(api.DbFactory, Credentials(users.Email("repeat")));
        Assert.Equal("user.admin_exists", repeated.Error?.Code);
        using var admin = await api.LoginAsync(email, Password);
        await ExpectAsync(admin.GetAsync("/api/auth"), HttpStatusCode.OK);

        // Exercise the same seeder as Development startup, with all seed writes rolled back.
        await using var db = await api.OpenDbAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var before = await db.Users.AsNoTracking().SingleAsync(user => user.Email == email);
        await DevelopmentDataSeeder.SeedAsync(db, api.ContentRoot);
        db.ChangeTracker.Clear();
        await DevelopmentDataSeeder.SeedAsync(db, api.ContentRoot);
        var after = await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(user => user.Email == email);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(UserRoles.Admin, after.Role);
        Assert.True(after.IsActive);
        Assert.False(after.IsDeleted);
        Assert.Equal(before.PasswordHash, after.PasswordHash);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        await transaction.RollbackAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BootstrapRefusesAnyPriorAdminIncludingInactiveAndDeleted(bool deleted)
    {
        await using var users = new Accounts(api);
        var original = await users.AddAsync("prior", UserRoles.Admin, active: false, deleted: deleted);
        var result = await AccountProvisioning.CreateInitialAdminAsync(api.DbFactory, Credentials(users.Email("attempt")));
        Assert.Equal("user.admin_exists", result.Error?.Code);
        await using var db = await api.OpenDbAsync();
        var saved = await db.Users.IgnoreQueryFilters().SingleAsync(user => user.Id == original.Id);
        Assert.Equal(original.PasswordHash, saved.PasswordHash);
        Assert.Equal(deleted, saved.IsDeleted);
        Assert.False(saved.IsActive);
        Assert.False(await db.Users.IgnoreQueryFilters().AnyAsync(user => user.Email == users.Email("attempt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BootstrapRefusesExistingEmailWithoutPromotingOrRestoring(bool deleted)
    {
        await using var users = new Accounts(api);
        var user = await users.AddAsync("existing", UserRoles.Student, active: !deleted, deleted: deleted);
        var result = await AccountProvisioning.CreateInitialAdminAsync(api.DbFactory, Credentials(user.Email));
        Assert.Equal("user.duplicate_email", result.Error?.Code);
        await using var db = await api.OpenDbAsync();
        var saved = await db.Users.IgnoreQueryFilters().SingleAsync(entry => entry.Id == user.Id);
        Assert.Equal(UserRoles.Student, saved.Role);
        Assert.Equal(deleted, saved.IsDeleted);
        Assert.Equal(!deleted, saved.IsActive);
        Assert.Equal(user.PasswordHash, saved.PasswordHash);
    }

    private static AccountCredentials Credentials(string email) => new(email, "Initial", "Admin", Password);
    private static UserCreateRequest NewAccount(string email) => new(email, "Test", "Account", Password, "Student");

    private static async Task<string> CsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/antiforgery/token");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("token").GetString()!;
    }

    private static async Task<HttpResponseMessage> PostAsync<T>(HttpClient client, string? csrf, T request)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, Route) { Content = JsonContent.Create(request) };
        if (csrf is not null)
            message.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(message);
    }

    private static async Task<HttpResponseMessage> PatchAsync(HttpClient client, string route, string csrf,
        params (string Name, string Value)[] fields)
    {
        using var content = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
            content.Add(new StringContent(value), name);
        using var message = new HttpRequestMessage(HttpMethod.Patch, route) { Content = content };
        message.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(message);
    }

    private static async Task ExpectAsync(Task<HttpResponseMessage> request, HttpStatusCode status)
    {
        using var response = await request;
        Assert.Equal(status, response.StatusCode);
    }

    private sealed class Accounts(WorkspaceApiFactory api) : IAsyncDisposable
    {
        private readonly string prefix = $"provisioning-{Guid.NewGuid():N}-";
        private static readonly string Hash = Argon2.Hash(Password);
        internal string Email(string name) => $"{prefix}{name}@example.test";

        internal async Task<User> AddAsync(string name, UserRoles role, bool active = true, bool deleted = false)
        {
            var user = new User
            {
                Email = Email(name), FirstName = name, LastName = "Fixture", Role = role, PasswordHash = Hash,
                IsActive = active, IsDeleted = deleted, DeletedAt = deleted ? DateTime.UtcNow : null
            };
            await using var db = await api.OpenDbAsync();
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return user;
        }

        public async ValueTask DisposeAsync()
        {
            await using var db = await api.OpenDbAsync();
            await db.Users.IgnoreQueryFilters().Where(user => user.Email.StartsWith(prefix)).ExecuteDeleteAsync();
        }
    }
}
