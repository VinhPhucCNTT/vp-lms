using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Users;
using Isopoh.Cryptography.Argon2;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class AdminUserDirectoryTests(WorkspaceApiFactory api)
{
    private const string Route = "/api/admin/users";
    private const string Password = "Directory fixture password";

    [Fact]
    public async Task OnlyAdminsCanReadAndResponseContainsOnlyDirectoryFields()
    {
        await using var users = new DirectoryAccounts(api);
        var admin = await users.AddAsync("admin", UserRoles.Admin);
        var instructor = await users.AddAsync("instructor", UserRoles.Instructor, active: false);
        var student = await users.AddAsync("student", UserRoles.Student);
        var activeInstructor = await users.AddAsync("live-instructor", UserRoles.Instructor);
        await users.AddAsync("deleted-active", UserRoles.Admin, deleted: true);
        await users.AddAsync("deleted-inactive", UserRoles.Student, active: false, deleted: true);

        using var anonymous = api.CreateClient();
        using var studentClient = await api.LoginAsync(student.Email, Password);
        using var instructorClient = await api.LoginAsync(activeInstructor.Email, Password);
        using var adminClient = await api.LoginAsync(admin.Email, Password);
        await ExpectStatus(anonymous, Route, HttpStatusCode.Unauthorized);
        await ExpectStatus(studentClient, Route, HttpStatusCode.Forbidden);
        await ExpectStatus(instructorClient, Route, HttpStatusCode.Forbidden);

        var before = await users.SnapshotAsync();
        using var response = await adminClient.GetAsync(ListUrl(users.Prefix));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        AssertFields(json.RootElement, "pageNumber", "pageSize", "maxCount", "data");
        foreach (var row in json.RootElement.GetProperty("data").EnumerateArray())
            AssertFields(row, "id", "firstName", "lastName", "email", "role", "isActive", "createdAt");
        var page = json.RootElement.Deserialize<PaginatedResponse<UserDirectoryRow>>(JsonSerializerOptions.Web)!;
        Assert.Equal((1, 10, 4), (page.PageNumber, page.PageSize, page.MaxCount));
        Assert.Equal(4, page.Data.Count);
        foreach (var expected in new[] { admin, instructor, student, activeInstructor })
        {
            var row = Assert.Single(page.Data, entry => entry.Id == api.Encode(expected.Id));
            Assert.Equal(expected.FirstName, row.FirstName);
            Assert.Equal(expected.LastName, row.LastName);
            Assert.Equal(expected.Email, row.Email);
            Assert.Equal(expected.Role.ToString(), row.Role);
            Assert.Equal(expected.IsActive, row.IsActive);
            Assert.Equal(expected.CreatedAt, row.CreatedAt);
            Assert.Equal(DateTimeKind.Utc, row.CreatedAt.Kind);
        }
        Assert.True(before == await users.SnapshotAsync(), "The directory request changed account records.");
    }

    [Fact]
    public async Task PostgresSearchesNamesAndEmailWithLiteralEscapesAndKeepsCaseDistinctAccounts()
    {
        await using var users = new DirectoryAccounts(api);
        var admin = await users.AddAsync("admin", UserRoles.Admin);
        var mixed = await users.AddAsync("Case", UserRoles.Student, firstName: "Avery" + users.Prefix,
            lastName: "Danvers" + users.Prefix);
        var lower = await users.AddAsync("case", UserRoles.Instructor);
        var literal = await users.AddAsync("literal", UserRoles.Student,
            firstName: users.Prefix + @"a%b_c\d");
        await users.AddAsync("decoy-percent", UserRoles.Student, firstName: users.Prefix + @"axyzb_c\d");
        await users.AddAsync("decoy-underscore", UserRoles.Student, firstName: users.Prefix + @"a%btc\d");
        await users.AddAsync("decoy-escape", UserRoles.Student, firstName: users.Prefix + "a%b_cd");
        using var client = await api.LoginAsync(admin.Email, Password);

        foreach (var term in new[] { mixed.FirstName, mixed.LastName, mixed.FirstName + " " + mixed.LastName })
        {
            var page = await ReadPage(client, ListUrl(" " + term.ToUpperInvariant() + " "));
            Assert.Equal(1, page.MaxCount);
            Assert.Equal(mixed.Email, Assert.Single(page.Data).Email);
        }
        var emailPage = await ReadPage(client, ListUrl(mixed.Email.ToUpperInvariant()));
        Assert.Equal(2, emailPage.MaxCount);
        Assert.Equal(new[] { mixed.Email, lower.Email }.Order(), emailPage.Data.Select(row => row.Email).Order());

        var escaped = await ReadPage(client, ListUrl(literal.FirstName));
        Assert.Equal(1, escaped.MaxCount);
        Assert.Equal(literal.Email, Assert.Single(escaped.Data).Email);
    }

    [Fact]
    public async Task FiltersBeforeCountAndPagesByCreationTimeThenId()
    {
        await using var users = new DirectoryAccounts(api);
        var admin = await users.AddAsync("admin", UserRoles.Admin);
        var older = await users.AddAsync("older", UserRoles.Instructor, active: false,
            createdAt: DirectoryAccounts.CreatedAt.AddDays(-1));
        var lowerId = await users.AddAsync("lower-id", UserRoles.Instructor, active: false);
        var higherId = await users.AddAsync("higher-id", UserRoles.Instructor, active: false);
        await users.AddAsync("deleted", UserRoles.Instructor, active: false, deleted: true);
        await users.AddAsync("active", UserRoles.Instructor);
        await users.AddAsync("wrong-role", UserRoles.Student, active: false);
        var newest = await users.AddAsync("newest", UserRoles.Instructor, active: false,
            createdAt: DirectoryAccounts.CreatedAt.AddDays(1));
        var lateInsert = await users.AddAsync("late-insert", UserRoles.Instructor, active: false,
            createdAt: DirectoryAccounts.CreatedAt.AddDays(-2));
        using var client = await api.LoginAsync(admin.Email, Password);

        var filter = ListUrl(users.Prefix) + "&role=instructor&isActive=false&pageSize=2&pageNumber=";
        var first = await ReadPage(client, filter + "1");
        var second = await ReadPage(client, filter + "2");
        var third = await ReadPage(client, filter + "3");
        var beyond = await ReadPage(client, filter + "4");
        foreach (var (number, page) in new[] { (1, first), (2, second), (3, third), (4, beyond) })
            Assert.Equal((number, 2, 5), (page.PageNumber, page.PageSize, page.MaxCount));
        Assert.Equal(new[] { newest.Email, higherId.Email }, first.Data.Select(row => row.Email));
        Assert.Equal(new[] { lowerId.Email, older.Email }, second.Data.Select(row => row.Email));
        Assert.Equal(lateInsert.Email, Assert.Single(third.Data).Email);
        Assert.Empty(beyond.Data);
    }

    [Fact]
    public async Task RejectsMalformedQueriesAndOffsetOverflow()
    {
        await using var users = new DirectoryAccounts(api);
        var admin = await users.AddAsync("admin", UserRoles.Admin);
        using var client = await api.LoginAsync(admin.Email, Password);
        foreach (var invalid in new[]
        {
            "pageNumber=0", "pageNumber=abc", "pageNumber=2147483647&pageSize=2", "pageSize=0",
            "pageSize=101", "pageSize=NaN", "role=2", "role=owner", "isActive=1", "isActive=unknown",
            "search=bad%0Avalue", "search=" + new string('a', 256)
        })
            await ExpectStatus(client, Route + "?" + invalid, HttpStatusCode.BadRequest);

        var largest = await ReadPage(client, ListUrl(users.Prefix) + "&pageSize=100");
        Assert.Equal(100, largest.PageSize);
        Assert.Equal(admin.Email, Assert.Single(largest.Data).Email);
    }

    [Fact]
    public async Task ConfirmedProvisioningAppearsInTheAuthoritativeDirectory()
    {
        await using var users = new DirectoryAccounts(api);
        var admin = await users.AddAsync("admin", UserRoles.Admin);
        using var client = await api.LoginAsync(admin.Email, Password);
        var email = users.Email("created");
        var lookup = ListUrl(email) + "&role=Student&isActive=true";
        var account = new UserCreateRequest(email, "New", "Student", Password, "Student");
        using var rejected = await client.PostAsJsonAsync("/api/user", account);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(0, (await ReadPage(client, lookup)).MaxCount);

        using var csrf = await client.GetAsync("/api/antiforgery/token");
        csrf.EnsureSuccessStatusCode();
        using var csrfJson = JsonDocument.Parse(await csrf.Content.ReadAsStringAsync());
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/user") { Content = JsonContent.Create(account) };
        request.Headers.Add("X-CSRF-TOKEN", csrfJson.RootElement.GetProperty("token").GetString());
        using var created = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var receipt = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Equal(0, receipt.RootElement.GetProperty("role").GetInt32());

        var directory = await ReadPage(client, lookup);
        Assert.Equal(1, directory.MaxCount);
        var row = Assert.Single(directory.Data);
        Assert.Equal(receipt.RootElement.GetProperty("id").GetString(), row.Id);
        Assert.Equal(email, row.Email);
        Assert.Equal("Student", row.Role);
        Assert.True(row.IsActive);
    }

    private static string ListUrl(string search) => Route + "?search=" + Uri.EscapeDataString(search);

    private static void AssertFields(JsonElement value, params string[] expected) =>
        Assert.Equal(expected.Order(), value.EnumerateObject().Select(property => property.Name).Order());

    private static async Task ExpectStatus(HttpClient client, string path, HttpStatusCode status)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(status, response.StatusCode);
    }

    private static async Task<PaginatedResponse<UserDirectoryRow>> ReadPage(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PaginatedResponse<UserDirectoryRow>>())!;
    }

    private sealed class DirectoryAccounts(WorkspaceApiFactory api) : IAsyncDisposable
    {
        private static readonly string Hash = Argon2.Hash(Password);
        internal static readonly DateTime CreatedAt = new(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
        internal string Prefix { get; } = $"directory-{Guid.NewGuid():N}-";

        internal string Email(string suffix) => $"{Prefix}{suffix}@example.test";

        internal async Task<User> AddAsync(string suffix, UserRoles role, bool active = true, bool deleted = false,
            string? firstName = null, string? lastName = null, DateTime? createdAt = null)
        {
            var timestamp = createdAt ?? CreatedAt;
            var user = new User
            {
                Email = Email(suffix), FirstName = firstName ?? suffix, LastName = lastName ?? "Fixture",
                Role = role, PasswordHash = Hash, IsActive = active, IsDeleted = deleted,
                DeletedAt = deleted ? CreatedAt.AddDays(1) : null
            };
            await using var db = await api.OpenDbAsync();
            db.Users.Add(user);
            await db.SaveChangesAsync();
            // SaveChanges assigns the insert timestamp. Set the fixture value afterward to exercise real ties.
            await db.Users.Where(entry => entry.Id == user.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.CreatedAt, timestamp));
            user.CreatedAt = timestamp;
            return user;
        }

        internal async Task<string> SnapshotAsync()
        {
            await using var db = await api.OpenDbAsync();
            return JsonSerializer.Serialize(await db.Users.AsNoTracking()
                .Where(user => user.Email.StartsWith(Prefix)).OrderBy(user => user.Id).ToListAsync());
        }

        public async ValueTask DisposeAsync()
        {
            await using var db = await api.OpenDbAsync();
            await db.Users.Where(user => user.Email.StartsWith(Prefix)).ExecuteDeleteAsync();
        }
    }
}
