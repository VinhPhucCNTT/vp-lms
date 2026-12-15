using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Backend.Api.Core.Types;
using Backend.Api.Core.Common;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class DepartmentManagementTests(WorkspaceApiFactory api)
{
    private const string ListUrl = "/api/departments";
    private const string AdminUrl = "/api/admin/departments";
    private readonly string prefix = $"dept-it-{Guid.NewGuid():N}";

    [Fact]
    public async Task DepartmentPermissionsValidationPersistenceAndUniqueWriteRaces()
    {
        await using var cleanup = new DepartmentCleanup(api, prefix);
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var adminAccount = await data.AddAdminAsync();
        using var admin = await data.LoginAsync(adminAccount);
        using var student = await data.LoginAsync(data.Student);
        using var owner = await data.LoginAsync(data.Owner);
        using var anonymous = api.CreateClient();
        var token = await CsrfAsync(admin);
        await Status(anonymous.GetAsync(ListUrl), HttpStatusCode.Unauthorized);
        await Status(student.GetAsync(ListUrl), HttpStatusCode.Forbidden);
        await Status(owner.GetAsync(ListUrl), HttpStatusCode.OK);

        var name = prefix + " École";
        using var first = await Write(admin, HttpMethod.Post, AdminUrl, token, " " + name + " ");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var department = (await first.Content.ReadFromJsonAsync<DepartmentSummary>())!;
        Assert.Equal(name, department.Name);
        var url = $"{AdminUrl}/{department.Id}";

        foreach (var (caller, expected) in new[] { (owner, HttpStatusCode.Forbidden), (student, HttpStatusCode.Forbidden), (anonymous, HttpStatusCode.Unauthorized) })
        {
            var csrf = caller == anonymous ? null : await CsrfAsync(caller);
            await Status(Write(caller, HttpMethod.Post, AdminUrl, csrf, name), expected);
            await Status(Write(caller, HttpMethod.Patch, url, csrf, name), expected);
            await Status(Write(caller, HttpMethod.Delete, url, csrf), expected);
        }

        await Status(Write(admin, HttpMethod.Post, AdminUrl, null, name), HttpStatusCode.BadRequest);
        await Status(Write(admin, HttpMethod.Patch, url, null, name), HttpStatusCode.BadRequest);
        await Status(Write(admin, HttpMethod.Delete, url, null), HttpStatusCode.BadRequest);
        await Status(Write(admin, HttpMethod.Post, AdminUrl, token, "  "), HttpStatusCode.BadRequest);
        await Status(Write(admin, HttpMethod.Post, AdminUrl, token, new string('a', 201)), HttpStatusCode.BadRequest);
        await Status(Write(admin, HttpMethod.Post, AdminUrl, token, new string('a', 9000)), HttpStatusCode.RequestEntityTooLarge);
        using var invalid = new HttpRequestMessage(HttpMethod.Post, AdminUrl)
        {
            Content = new StringContent("""{"name":"one","name":"two"}""", System.Text.Encoding.UTF8, "application/json")
        };
        invalid.Headers.Add("X-CSRF-TOKEN", token);
        await Status(admin.SendAsync(invalid), HttpStatusCode.BadRequest);
        await Status(Write(admin, HttpMethod.Patch, AdminUrl + "/invalid!", token, name), HttpStatusCode.BadRequest);

        var upper = prefix + " ÉCOLE";
        var renamed = await ReadAsync<DepartmentSummary>(Write(admin, HttpMethod.Patch, url, token, upper));
        Assert.Equal(department.Id, renamed.Id);
        Assert.Equal(upper, renamed.Name);
        await Conflict(Write(admin, HttpMethod.Post, AdminUrl, token, name), "department.duplicate_name");
        var distinct = await Create(admin, token, prefix + " Ecole");
        Assert.NotEqual(renamed.Id, distinct.Id);
        Assert.Contains(renamed, await ReadAsync<DepartmentSummary[]>(owner.GetAsync(ListUrl)));

        var competing = prefix + " Competing";
        using var secondAdmin = await data.LoginAsync(adminAccount);
        var secondToken = await CsrfAsync(secondAdmin);
        var simultaneous = await Task.WhenAll(
            Write(admin, HttpMethod.Post, AdminUrl, token, competing),
            Write(secondAdmin, HttpMethod.Post, AdminUrl, secondToken, prefix + " COMPETING"));
        Assert.Single(simultaneous, response => response.StatusCode == HttpStatusCode.Created);
        await Conflict(Task.FromResult(Assert.Single(simultaneous, response => response.StatusCode == HttpStatusCode.Conflict)), "department.duplicate_name");
        foreach (var response in simultaneous) response.Dispose();

        simultaneous = await Task.WhenAll(
            Write(admin, HttpMethod.Patch, url, token, prefix + " Unified"),
            Write(secondAdmin, HttpMethod.Patch, $"{AdminUrl}/{distinct.Id}", secondToken, prefix + " UNIFIED"));
        Assert.Single(simultaneous, response => response.StatusCode == HttpStatusCode.OK);
        await Conflict(Task.FromResult(Assert.Single(simultaneous, response => response.StatusCode == HttpStatusCode.Conflict)), "department.duplicate_name");
        foreach (var response in simultaneous) response.Dispose();

        var reusable = await Create(admin, token, prefix + " Reusable");
        await Status(Write(admin, HttpMethod.Delete, $"{AdminUrl}/{reusable.Id}", token), HttpStatusCode.NoContent);
        await Status(Write(admin, HttpMethod.Delete, $"{AdminUrl}/{reusable.Id}", token), HttpStatusCode.NotFound);
        Assert.NotEqual(reusable.Id, (await Create(admin, token, prefix + " REUSABLE")).Id);
    }

    [Fact]
    public async Task OwnedAssociationProjectsAcrossReadsAndLeavesCourseStateAndRetentionIntact()
    {
        await using var cleanup = new DepartmentCleanup(api, prefix);
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var admin = await data.LoginAsync(await data.AddAdminAsync());
        using var owner = await data.LoginAsync(data.Owner);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var student = await data.LoginAsync(data.Student);
        var adminToken = await CsrfAsync(admin);
        var ownerToken = await CsrfAsync(owner);
        var otherToken = await CsrfAsync(other);
        var first = await Create(admin, adminToken, prefix + " First");
        var second = await Create(admin, adminToken, prefix + " Second");
        var secondId = api.Sqids.Decode(second.Id).Single();

        foreach (var field in new[] { Array.Empty<(string, string)>(), new[] { ("departmentId", "") }, new[] { ("departmentId", first.Id) } })
        {
            var course = await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Post, "/api/course", ownerToken,
                [("title", prefix + Guid.NewGuid().ToString("N")), ..field]));
            Assert.Equal(field.Length > 0 && field[0].Item2 == first.Id ? first : null, course.Department);
            Assert.False(course.IsPublished);
            Assert.False(course.EnrollmentOpen);
        }

        var url = data.CourseUrl;
        foreach (var (caller, csrf) in new[] { (admin, adminToken), (other, otherToken) })
            foreach (var selection in new[] { first.Id, "invalid!", api.Encode(long.MaxValue) })
                await Status(SendAsync(caller, HttpMethod.Patch, url, csrf, [("departmentId", selection)]), HttpStatusCode.NotFound);

        await Status(SendAsync(owner, HttpMethod.Patch, url, ownerToken,
            [("departmentId", first.Id), ("departmentId", "")]), HttpStatusCode.BadRequest);
        await Status(SendAsync(owner, HttpMethod.Patch, url, ownerToken,
            [("departmentId", first.Id), ("enrollmentOpen", "true")]), HttpStatusCode.BadRequest);
        await Conflict(SendAsync(owner, HttpMethod.Patch, url, ownerToken,
            [("departmentId", api.Encode(long.MaxValue)), ("description", "must roll back")]), "course.department_unavailable");
        await Conflict(SendAsync(owner, HttpMethod.Post, "/api/course", ownerToken,
            [("departmentId", api.Encode(long.MaxValue)), ("title", prefix + " Stale")]), "course.department_unavailable");

        var ownerDetail = $"/api/course/instructor/{api.Encode(data.Course.Id)}";
        var before = await ReadAsync<CourseSetResponse>(owner.GetAsync(ownerDetail));
        var assigned = await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Patch, url, ownerToken,
            [("departmentId", first.Id)]));
        Assert.Equal(before with { Department = first }, assigned);
        Assert.Equal(data.Course.Description, assigned.Description);
        Assert.Equal(first, (await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Patch, url, ownerToken,
            [("description", "New description")]))).Department);
        Assert.Equal(second, (await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Patch, url, ownerToken,
            [("departmentId", second.Id)]))).Department);

        await using var db = await api.OpenDbAsync();
        var progress = new Backend.Persistence.Entities.Learning.ActivityProgress
        {
            ActivityId = data.FirstActivity.Id, UserId = data.Student.Id, IsCompleted = true, CompletedAt = DateTime.UtcNow
        };
        db.ActivityProgress.Add(progress);
        await db.SaveChangesAsync();
        var timestamp = await db.Courses.Where(c => c.Id == data.Course.Id).Select(c => c.UpdatedAt).SingleAsync();
        var renamed = await ReadAsync<DepartmentSummary>(Write(admin, HttpMethod.Patch, $"{AdminUrl}/{second.Id}", adminToken, prefix + " Renamed"));
        Assert.Equal(timestamp, await db.Courses.Where(c => c.Id == data.Course.Id).Select(c => c.UpdatedAt).SingleAsync());
        Assert.Equal(renamed, (await ReadAsync<CourseSetResponse>(owner.GetAsync(ownerDetail))).Department);
        Assert.Equal(renamed, Assert.Single((await ReadAsync<PaginatedResponse<InstructorCourseResponse>>(
            owner.GetAsync($"/api/course/instructor?title={data.Course.Title}"))).Data).Info.Department);
        Assert.Equal(renamed, (await ReadAsync<CourseDetailResponse>(student.GetAsync(url))).Department);
        Assert.Equal(renamed, Assert.Single((await ReadAsync<PaginatedResponse<StudentCourseResponse>>(
            student.GetAsync("/api/course/student"))).Data).Info!.Department);
        var explore = await ReadAsync<ExploreCourseResponse>(student.GetAsync("/api/course/explore"));
        Assert.Equal(renamed, Assert.Single(explore.ByDepartment[renamed.Name]).Department);
        Assert.DoesNotContain(second.Name, explore.ByDepartment.Keys);
        var generic = await ReadAsync<PaginatedResponse<CourseDetailResponse>>(
            student.GetAsync("/api/course?enrollmentOpen=false&pageSize=100"));
        Assert.Equal(renamed, Assert.Single(generic.Data, course => course.Id == before.Id).Department);
        await Status(student.GetAsync(data.LessonUrl(data.FirstActivity)), HttpStatusCode.OK);
        await Conflict(Write(admin, HttpMethod.Delete, $"{AdminUrl}/{second.Id}", adminToken), "department.in_use");

        var retained = new Course { Title = prefix + " Retained", InstructorId = data.Owner.Id, DepartmentId = secondId, IsDeleted = true };
        db.Courses.Add(retained);
        await db.SaveChangesAsync();
        var cleared = await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Patch, url, ownerToken, [("departmentId", "")]));
        Assert.Null(cleared.Department);
        Assert.True(cleared.IsPublished);
        Assert.False(cleared.EnrollmentOpen);
        Assert.Contains((await ReadAsync<ExploreCourseResponse>(student.GetAsync("/api/course/explore"))).WithoutDepartment,
            course => course.Id == before.Id);
        await Conflict(Write(admin, HttpMethod.Delete, $"{AdminUrl}/{second.Id}", adminToken), "department.in_use");
        Assert.Equal(secondId, await db.Courses.IgnoreQueryFilters().Where(c => c.Id == retained.Id).Select(c => c.DepartmentId).SingleAsync());
        Assert.True(await db.Enrollments.AnyAsync(e => e.CourseId == data.Course.Id && e.UserId == data.Student.Id));
        await Status(student.GetAsync(data.LessonUrl(data.FirstActivity)), HttpStatusCode.OK);
        Assert.False(await db.Courses.IgnoreQueryFilters().AnyAsync(c => c.Title == prefix + " Stale"));
        Assert.True(await db.ActivityProgress.AnyAsync(row => row.Id == progress.Id && row.IsCompleted));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AssociationAndRemovalRacesUseTheForeignKey(bool removalWins)
    {
        await using var cleanup = new DepartmentCleanup(api, prefix);
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var pause = new WritePause(removalWins ? "UPDATE courses" : "DELETE FROM departments");
        await using var paused = api.WithCommandInterceptor(pause);
        using var pausedClient = paused.CreateClient();
        var adminAccount = await data.AddAdminAsync();
        using var admin = await data.LoginAsync(adminAccount);
        using var owner = await data.LoginAsync(data.Owner);
        using var handler = await api.LoginAsync(removalWins ? data.Owner.Email : adminAccount.Email, WorkspaceData.Password, pausedClient);
        var ownerToken = await CsrfAsync(owner);
        var adminToken = await CsrfAsync(admin);
        var pausedToken = await CsrfAsync(handler);
        var department = await Create(admin, adminToken, prefix);
        var url = $"{AdminUrl}/{department.Id}";

        var pending = removalWins
            ? SendAsync(handler, HttpMethod.Patch, data.CourseUrl, pausedToken, [("departmentId", department.Id), ("description", "changed")])
            : Write(handler, HttpMethod.Delete, url, pausedToken);
        try
        {
            await pause.Reached.WaitAsync(TimeSpan.FromSeconds(15));
            if (removalWins)
                await Status(Write(admin, HttpMethod.Delete, url, adminToken), HttpStatusCode.NoContent);
            else
                await Status(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, ownerToken, [("departmentId", department.Id)]), HttpStatusCode.OK);
        }
        finally
        {
            pause.Release();
        }
        await Conflict(pending, removalWins ? "course.department_unavailable" : "department.in_use");
        var saved = await ReadAsync<CourseSetResponse>(owner.GetAsync($"/api/course/instructor/{api.Encode(data.Course.Id)}"));
        Assert.Equal(removalWins ? null : department, saved.Department);
        Assert.Equal(data.Course.Description, saved.Description);
    }

    private static Task<DepartmentSummary> Create(HttpClient admin, string csrf, string name)
        => ReadAsync<DepartmentSummary>(Write(admin, HttpMethod.Post, AdminUrl, csrf, name));

    private static async Task<HttpResponseMessage> Write(HttpClient client, HttpMethod method, string path, string? csrf, string? name = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        if (name is not null) request.Content = JsonContent.Create(new { name });
        return await client.SendAsync(request);
    }

    private static async Task Status(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        using var response = await request;
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task Conflict(Task<HttpResponseMessage> request, string code)
    {
        using var response = await request;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<Error>())?.Code);
    }

    private sealed class DepartmentCleanup(WorkspaceApiFactory api, string prefix) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using var db = await api.OpenDbAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM departments WHERE starts_with(name COLLATE \"C\", {prefix})");
        }
    }

    private sealed class WritePause(string sqlPrefix) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Reached => reached.Task;
        public void Release() => released.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await Pause(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await Pause(command, cancellationToken);
            return result;
        }

        private async Task Pause(DbCommand command, CancellationToken cancellationToken)
        {
            if (command.CommandText.TrimStart().StartsWith(sqlPrefix, StringComparison.Ordinal))
            {
                reached.TrySetResult();
                await released.Task.WaitAsync(cancellationToken);
            }
        }
    }
}
