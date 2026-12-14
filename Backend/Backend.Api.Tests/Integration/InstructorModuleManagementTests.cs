using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class InstructorModuleManagementTests(WorkspaceApiFactory api)
{
    [Fact]
    public async Task ManagementUsesActualLiveOwnershipRoleAndAntiforgery()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var adminUser = await data.AddAdminAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var admin = await data.LoginAsync(adminUser);
        using var anonymous = api.CreateClient();
        var moduleId = api.Encode(data.MainModule.Id);
        var request = new ModuleCreateRequest("Valid", null, Guid.NewGuid());

        async Task AssertWrites(HttpClient client, string? csrf, HttpStatusCode expected, string courseId, string targetId)
        {
            await ExpectAsync(JsonAsync(client, HttpMethod.Post, $"/api/course/{courseId}/modules", csrf, request), expected);
            await ExpectAsync(JsonAsync(client, HttpMethod.Put, $"/api/module/{targetId}", csrf, new ModuleMetadataRequest("Denied", null)), expected);
            foreach (var verb in new[] { "publish", "unpublish" })
                await ExpectAsync(JsonAsync(client, HttpMethod.Post, $"/api/module/{verb}/{targetId}?courseId={courseId}", csrf), expected);
        }

        var courseId = api.Encode(data.Course.Id);
        var list = ManagementUrl(data.Course.Id);
        var ownerToken = await CsrfAsync(owner);
        var adminToken = await CsrfAsync(admin);
        foreach (var (client, csrf, status) in new[]
        {
            (anonymous, (string?)null, HttpStatusCode.Unauthorized), (student, await CsrfAsync(student), HttpStatusCode.Forbidden),
            (other, await CsrfAsync(other), HttpStatusCode.NotFound), (admin, adminToken, HttpStatusCode.NotFound)
        })
        {
            await ExpectAsync(client.GetAsync(list), status);
            await AssertWrites(client, csrf, status, courseId, moduleId);
        }
        foreach (var csrf in new[] { null, "invalid" })
            await AssertWrites(owner, csrf, HttpStatusCode.BadRequest, courseId, moduleId);

        await using (var db = await api.OpenDbAsync())
        {
            var modules = await db.CourseModules.Where(m => m.CourseId == data.Course.Id).ToListAsync();
            Assert.Equal(3, modules.Count);
            Assert.True(Assert.Single(modules, m => m.Id == data.MainModule.Id).IsPublished);
            Assert.Equal(data.MainModule.Title, Assert.Single(modules, m => m.Id == data.MainModule.Id).Title);
        }

        var adminCourse = await ReadAsync<CourseSetResponse>(SendAsync(admin, HttpMethod.Post, "/api/course", adminToken,
            [("title", data.Course.Title + " admin")]));
        var adminCourseId = Assert.Single(api.Sqids.Decode(adminCourse.Id));
        data.TrackCourse(adminCourseId);
        Assert.False(adminCourse.IsPublished);
        var empty = await ReadAsync<PaginatedResponse<ModuleSetResponse>>(admin.GetAsync(ManagementUrl(adminCourseId)));
        Assert.Empty(empty.Data);
        var created = await ReadAsync<ModuleSetResponse>(JsonAsync(admin, HttpMethod.Post, $"/api/course/{adminCourse.Id}/modules", adminToken, request));
        Assert.Equal(0, created.OrderIndex);
        Assert.False(created.IsPublished);
        Assert.Equal("Admin edit", (await ReadAsync<ModuleSetResponse>(JsonAsync(admin, HttpMethod.Put,
            $"/api/module/{created.Id}", adminToken, new ModuleMetadataRequest("Admin edit", null)))).Title);
        await ExpectAsync(JsonAsync(admin, HttpMethod.Post, $"/api/module/unpublish/{moduleId}?courseId={adminCourse.Id}", adminToken), HttpStatusCode.NotFound);
        Assert.True((await PublishAsync(admin, adminToken, created.Id, true)).IsPublished);
        Assert.True((await PublishAsync(admin, adminToken, created.Id, true)).IsPublished);

        foreach (var id in new[] { api.Encode(data.DeletedModule.Id), api.Encode(0) })
        {
            await ExpectAsync(JsonAsync(owner, HttpMethod.Put, $"/api/module/{id}", ownerToken, new ModuleMetadataRequest("Denied", null)), HttpStatusCode.NotFound);
            await ExpectAsync(JsonAsync(owner, HttpMethod.Post, $"/api/module/publish/{id}", ownerToken), HttpStatusCode.NotFound);
            await ExpectAsync(JsonAsync(owner, HttpMethod.Post, $"/api/module/unpublish/{id}", ownerToken), HttpStatusCode.NotFound);
        }
        await using (var db = await api.OpenDbAsync())
            await db.Courses.Where(c => c.Id == data.Course.Id).ExecuteUpdateAsync(set => set.SetProperty(c => c.IsDeleted, true));
        await ExpectAsync(owner.GetAsync(list), HttpStatusCode.NotFound);
        await AssertWrites(owner, ownerToken, HttpStatusCode.NotFound, courseId, moduleId);
        await ExpectAsync(owner.GetAsync(ManagementUrl(0)), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, $"/api/course/{api.Encode(0)}/modules", ownerToken, request), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ListsDraftsInStablePagesAndValidatesInputsBeforeWriting()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var list = ManagementUrl(data.Course.Id);
        var module = $"/api/module/{api.Encode(data.MainModule.Id)}";
        var draft = await ReadAsync<PaginatedResponse<ModuleSetResponse>>(owner.GetAsync(list + "?pageSize=1"));
        Assert.Equal(3, draft.MaxCount);
        Assert.False(Assert.Single(draft.Data).IsPublished);
        Assert.Equal("Draft", Assert.Single(draft.Data).Title);
        var second = await ReadAsync<PaginatedResponse<ModuleSetResponse>>(owner.GetAsync(list + "?pageNumber=2&pageSize=1"));
        Assert.Equal("Empty", Assert.Single(second.Data).Title);
        var visible = await ReadAsync<PaginatedResponse<JsonElement>>(student.GetAsync(data.ModulesUrl));
        Assert.Equal(2, visible.MaxCount);
        Assert.All(visible.Data, row => Assert.False(row.TryGetProperty("isPublished", out _)));

        foreach (var query in new[] { "pageSize=0", "pageNumber=xyz", "creationOperationId=invalid", $"creationOperationId={Guid.Empty}" })
            await ExpectAsync(owner.GetAsync($"{list}?{query}"), HttpStatusCode.BadRequest);
        foreach (var request in new[]
        {
            new ModuleCreateRequest("Title", null, null), new ModuleCreateRequest("Title", null, Guid.Empty),
            new ModuleCreateRequest("   ", null, Guid.NewGuid()), new ModuleCreateRequest(new string('a', 201), null, Guid.NewGuid()),
            new ModuleCreateRequest("Title", new string('a', 10_001), Guid.NewGuid())
        })
            await ExpectAsync(JsonAsync(owner, HttpMethod.Post, data.ModulesUrl, csrf, request), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, data.ModulesUrl, csrf, new { title = "Title", creationOperationId = "bad" }), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, "/api/course/!/modules", csrf, new ModuleCreateRequest("Title", null, Guid.NewGuid())), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, module, csrf, new ModuleMetadataRequest(null, null)), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, "/api/module/!", csrf, new ModuleMetadataRequest("Title", null)), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, "/api/module/publish/!", csrf), HttpStatusCode.BadRequest);
        await using var db = await api.OpenDbAsync();
        Assert.Equal(4, await db.CourseModules.IgnoreQueryFilters().CountAsync(m => m.CourseId == data.Course.Id));
        Assert.Equal("Main", (await db.CourseModules.SingleAsync(m => m.Id == data.MainModule.Id)).Title);
        Assert.False(await db.RecentCourses.AnyAsync(r => r.CourseId == data.Course.Id));
    }

    [Fact]
    public async Task ConcurrentCreationAndReplayPreserveOneRowPerOperationAndAllocateOrderOnce()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        await using (var db = await api.OpenDbAsync())
        {
            await db.CourseModules.Where(m => m.Id == data.DraftModule.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.OrderIndex, 50));
            await db.CourseModules.IgnoreQueryFilters().Where(m => m.Id == data.DeletedModule.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.OrderIndex, 100));
        }
        var first = new ModuleCreateRequest("  Same title ", "", Guid.NewGuid());
        var second = first with { CreationOperationId = Guid.NewGuid() };
        Task<ModuleSetResponse> Create(ModuleCreateRequest request) =>
            ReadAsync<ModuleSetResponse>(JsonAsync(owner, HttpMethod.Post, data.ModulesUrl, csrf, request));
        var writes = await Task.WhenAll(Create(first), Create(second), Create(first with { Title = "Same title", Description = null }));
        Assert.Equal(writes[0], writes[2]);
        Assert.NotEqual(writes[0].Id, writes[1].Id);
        Assert.Equal(new[] { 51, 52 }, writes.Take(2).Select(row => row.OrderIndex).Order());
        Assert.All(writes, row => { Assert.Equal("Same title", row.Title); Assert.Null(row.Description); Assert.False(row.IsPublished); });

        var list = ManagementUrl(data.Course.Id);
        var recovered = await ReadAsync<PaginatedResponse<ModuleSetResponse>>(owner.GetAsync($"{list}?pageSize=1&creationOperationId={first.CreationOperationId}"));
        Assert.Equal(writes[0], Assert.Single(recovered.Data));
        Assert.Equal(1, recovered.MaxCount);
        var absent = await ReadAsync<PaginatedResponse<ModuleSetResponse>>(owner.GetAsync($"{list}?creationOperationId={Guid.NewGuid()}"));
        Assert.Equal(0, absent.MaxCount);
        Assert.Empty(absent.Data);

        var id = writes[0].Id;
        var edit = JsonAsync(owner, HttpMethod.Put, $"/api/module/{id}", csrf,
            new { title = " Edited ", description = "Saved", isPublished = false, orderIndex = 100, courseId = "wrong" });
        await Task.WhenAll(ReadAsync<ModuleSetResponse>(edit), PublishAsync(owner, csrf, id, true));
        var current = await Create(first);
        Assert.Equal(writes[0] with { Title = "Edited", Description = "Saved", IsPublished = true }, current);
        await AssertConflictAsync(JsonAsync(owner, HttpMethod.Post, data.ModulesUrl, csrf, first with { Title = "Different" }),
            "module.creation_operation_conflict");
        Assert.Equal(current, await Create(first));
        var cleared = await ReadAsync<ModuleSetResponse>(JsonAsync(owner, HttpMethod.Put, $"/api/module/{id}", csrf, new ModuleMetadataRequest("Edited", "")));
        Assert.Equal(current with { Description = null }, cleared);
        await using (var db = await api.OpenDbAsync())
        {
            var saved = await db.CourseModules.Where(m => m.CourseId == data.Course.Id && m.CreationOperationId != null).ToListAsync();
            Assert.Equal(2, saved.Count);
            var row = Assert.Single(saved, m => m.CreationOperationId == first.CreationOperationId);
            Assert.Equal(id, api.Encode(row.Id));
            Assert.Equal(ModuleMetadata.Normalize(first.Title, first.Description).Value!.CreationFingerprint(), row.CreationFingerprint);
            Assert.Equal(cleared.OrderIndex, row.OrderIndex);
            Assert.True(row.IsPublished);
            Assert.False(await db.RecentCourses.AnyAsync(r => r.CourseId == data.Course.Id));
            db.Remove(row);
            await db.SaveChangesAsync();
        }
        await AssertConflictAsync(JsonAsync(owner, HttpMethod.Post, data.ModulesUrl, csrf, first), "module.creation_operation_reserved");
        var deleted = await ReadAsync<PaginatedResponse<ModuleSetResponse>>(owner.GetAsync($"{list}?creationOperationId={first.CreationOperationId}"));
        Assert.Empty(deleted.Data);
        await using var verification = await api.OpenDbAsync();
        var reserved = await verification.CourseModules.IgnoreQueryFilters().SingleAsync(m => m.CourseId == data.Course.Id && m.CreationOperationId == first.CreationOperationId);
        Assert.True(reserved.IsDeleted);
        Assert.Equal(id, api.Encode(reserved.Id));
        verification.CourseModules.Add(new CourseModule { CourseId = data.Course.Id, OrderIndex = 101, Title = "Duplicate ID", CreationOperationId = first.CreationOperationId });
        var violation = Assert.IsType<PostgresException>((await Assert.ThrowsAsync<DbUpdateException>(() => verification.SaveChangesAsync())).InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, violation.SqlState);
        Assert.Equal("ix_modules_course_id_creation_operation_id", violation.ConstraintName);
    }

    [Fact]
    public async Task CreationDoesNotOverflowOrderAndDatabaseUsesTheIntendedIndexPredicate()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        await using var db = await api.OpenDbAsync();
        var predicate = await db.Database.SqlQuery<string>($"""
            SELECT pg_get_expr(i.indpred, i.indrelid) AS "Value"
            FROM pg_index i
            JOIN pg_class c ON c.oid = i.indexrelid
            WHERE i.indrelid = 'modules'::regclass AND c.relname = 'ix_modules_course_id_creation_operation_id' AND i.indisunique
            """).SingleAsync();
        Assert.Equal("(creation_operation_id IS NOT NULL)", predicate);
        await db.CourseModules.Where(m => m.Id == data.DraftModule.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.OrderIndex, int.MaxValue));
        await AssertConflictAsync(JsonAsync(owner, HttpMethod.Post, data.ModulesUrl, csrf, new ModuleCreateRequest("Overflow", null, Guid.NewGuid())),
            "module.order_exhausted");
        Assert.Equal(4, await db.CourseModules.IgnoreQueryFilters().CountAsync(m => m.CourseId == data.Course.Id));
    }

    private string ManagementUrl(long courseId) => $"/api/course/instructor/{api.Encode(courseId)}/modules";

    [Fact]
    public async Task ModulePublicationGatesWorkspaceAndLessonsAndPreservesDescendantFlags()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var moduleId = api.Encode(data.MainModule.Id);
        var activities = data.ActivitiesUrl(data.MainModule);
        var lesson = data.LessonUrl(data.FirstActivity);
        await using var db = await api.OpenDbAsync();
        var descendants = db.CourseActivities.IgnoreQueryFilters().Where(a => a.ModuleId == data.MainModule.Id)
            .OrderBy(a => a.Id).Select(a => new { a.Id, a.IsPublished, a.IsDeleted });
        var original = await descendants.ToArrayAsync();
        var visible = await ReadAsync<PaginatedResponse<ModuleResponse>>(student.GetAsync(data.ModulesUrl));
        var before = await ReadAsync<PaginatedResponse<ActivityResponse>>(student.GetAsync(activities));
        Assert.Contains(visible.Data, row => row.Id == moduleId);
        await ExpectAsync(student.GetAsync(lesson), HttpStatusCode.OK);

        Assert.False((await PublishAsync(owner, csrf, moduleId, false)).IsPublished);
        Assert.False((await PublishAsync(owner, csrf, moduleId, false)).IsPublished);
        var hidden = await ReadAsync<PaginatedResponse<ModuleResponse>>(student.GetAsync(data.ModulesUrl));
        Assert.DoesNotContain(hidden.Data, row => row.Id == moduleId);
        await ExpectAsync(student.GetAsync(activities), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(lesson), HttpStatusCode.NotFound);
        await ExpectAsync(owner.GetAsync(activities), HttpStatusCode.OK);
        await ExpectAsync(owner.GetAsync(lesson), HttpStatusCode.OK);
        Assert.Equal(original, await descendants.ToArrayAsync());

        Assert.True((await PublishAsync(owner, csrf, moduleId, true)).IsPublished);
        var restored = await ReadAsync<PaginatedResponse<ActivityResponse>>(student.GetAsync(activities));
        Assert.Equal(before.Data.Select(a => a.Id), restored.Data.Select(a => a.Id));
        await ExpectAsync(student.GetAsync(lesson), HttpStatusCode.OK);
        Assert.Equal(original, await descendants.ToArrayAsync());

        await ExpectAsync(SendAsync(owner, HttpMethod.Post, data.CourseUrl + "/unpublish", csrf), HttpStatusCode.OK);
        Assert.False((await PublishAsync(owner, csrf, moduleId, false)).IsPublished);
        Assert.True((await PublishAsync(owner, csrf, moduleId, true)).IsPublished);
        await ExpectAsync(student.GetAsync(data.ModulesUrl), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(lesson), HttpStatusCode.NotFound);
    }

    internal static Task<ModuleSetResponse> PublishAsync(HttpClient owner, string csrf, string moduleId, bool published) =>
        ReadAsync<ModuleSetResponse>(JsonAsync(owner, HttpMethod.Post, $"/api/module/{(published ? "publish" : "unpublish")}/{moduleId}", csrf));

    internal static async Task<HttpResponseMessage> JsonAsync(HttpClient client, HttpMethod method, string url, string? csrf, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static async Task AssertConflictAsync(Task<HttpResponseMessage> request, string code)
    {
        using var response = await request;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }
}
