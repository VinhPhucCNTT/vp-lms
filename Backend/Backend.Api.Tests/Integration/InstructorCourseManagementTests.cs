using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class InstructorCourseManagementTests(WorkspaceApiFactory api)
{
    private const string ListUrl = "/api/course/instructor";
    private const string CreateUrl = "/api/course";

    [Fact]
    public async Task ListFiltersBeforePagingAndProjectsOnlyLiveOwnedCourses()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var prefix = data.Course.Title;
        await using (var db = await api.OpenDbAsync())
        {
            db.Courses.AddRange(
                new Course { InstructorId = data.Owner.Id, Title = prefix + " A" },
                new Course { InstructorId = data.Owner.Id, Title = prefix + " B" },
                new Course { InstructorId = data.Owner.Id, Title = prefix + " C", IsDeleted = true },
                new Course { InstructorId = data.OtherInstructor.Id, Title = prefix + " D" });
            await db.SaveChangesAsync();
        }

        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var anonymous = api.CreateClient();
        await ExpectAsync(anonymous.GetAsync(ListUrl), HttpStatusCode.Unauthorized);
        await ExpectAsync(student.GetAsync(ListUrl), HttpStatusCode.Forbidden);
        await ExpectAsync(owner.GetAsync(ListUrl + "?pageSize=101"), HttpStatusCode.BadRequest);
        await ExpectAsync(owner.GetAsync(ListUrl + "?isPublished=bogus"), HttpStatusCode.BadRequest);

        var first = await ReadAsync<PaginatedResponse<InstructorCourseResponse>>(owner.GetAsync(ListUrl + "?pageSize=1"));
        var item = Assert.Single(first.Data);
        Assert.Equal(3, first.MaxCount);
        Assert.Equal(api.Encode(data.Course.Id), item.Info.Id);
        Assert.Equal(data.Owner.FirstName, item.Info.InstructorFirstName);
        Assert.Equal(data.Owner.LastName, item.Info.InstructorLastName);
        Assert.Equal(1, item.Info.EnrollmentCount);
        Assert.True(item.IsPublished);

        var filter = ListUrl + "?isPublished=false&pageSize=1&title=" + Uri.EscapeDataString(prefix.ToUpperInvariant());
        foreach (var (page, suffix) in new[] { (1, " A"), (2, " B") })
        {
            var filtered = await ReadAsync<PaginatedResponse<InstructorCourseResponse>>(owner.GetAsync(filter + "&pageNumber=" + page));
            Assert.Equal(2, filtered.MaxCount);
            var row = Assert.Single(filtered.Data);
            Assert.Equal(prefix + suffix, row.Info.Title);
            Assert.False(row.IsPublished);
        }
        var literalPercent = await ReadAsync<PaginatedResponse<InstructorCourseResponse>>(owner.GetAsync(ListUrl + "?title=%25"));
        Assert.Empty(literalPercent.Data);
    }

    [Fact]
    public async Task NewCourseIsDiscoveredAndAdmitsStudentsOnlyWhilePublishedAndOpen()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Unenrolled);
        using var otherStudent = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var enrollmentCsrf = await CsrfAsync(student);
        var title = data.Course.Title + " New";
        var created = await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Post, CreateUrl, csrf,
            [("title", " " + title + " "), ("description", "Draft description"), ("enrollmentOpen", "true"),
             ("instructorId", api.Encode(data.OtherInstructor.Id)), ("isPublished", "true")]));
        var rowId = Track(data, created);
        Assert.Equal(api.Encode(data.Owner.Id), created.InstructorId);
        Assert.Equal(title, created.Title);
        Assert.False(created.IsPublished);
        Assert.False(created.EnrollmentOpen);
        var url = CreateUrl + "/" + created.Id;
        var enroll = "/api/enrollment/enroll/" + created.Id;
        Assert.Equal(created, await ReadAsync<CourseSetResponse>(owner.GetAsync(ListUrl + "/" + created.Id)));
        await AssertDiscoveryAsync(student, created.Id, false);
        await ExpectAsync(SendAsync(student, HttpMethod.Post, enroll, enrollmentCsrf), HttpStatusCode.BadRequest);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.NotFound);

        for (var repeat = 0; repeat < 2; repeat++)
        {
            var published = await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Post, url + "/publish", csrf));
            Assert.True(published.IsPublished);
            Assert.False(published.EnrollmentOpen);
        }

        await AssertDiscoveryAsync(student, created.Id, true);
        await ExpectAsync(SendAsync(student, HttpMethod.Post, enroll, enrollmentCsrf), HttpStatusCode.BadRequest);
        var opened = await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Patch, url, csrf, [("enrollmentOpen", "true")]));
        Assert.True(opened.IsPublished);
        Assert.True(opened.EnrollmentOpen);
        await ExpectAsync(SendAsync(student, HttpMethod.Post, enroll, null), HttpStatusCode.BadRequest);
        await ExpectAsync(SendAsync(student, HttpMethod.Post, enroll, "invalid"), HttpStatusCode.BadRequest);
        var enrollment = await ReadAsync<EnrollmentResponse>(SendAsync(student, HttpMethod.Post, enroll, enrollmentCsrf));
        await ExpectAsync(SendAsync(student, HttpMethod.Post, enroll, enrollmentCsrf), HttpStatusCode.BadRequest);
        Assert.Equal(created.Id, enrollment.CourseId);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.OK);
        await ExpectAsync(student.GetAsync(url + "/modules"), HttpStatusCode.OK);

        await ExpectAsync(SendAsync(owner, HttpMethod.Patch, url, csrf, [("enrollmentOpen", "false")]), HttpStatusCode.OK);
        await ExpectAsync(SendAsync(otherStudent, HttpMethod.Post, enroll, await CsrfAsync(otherStudent)), HttpStatusCode.BadRequest);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.OK);
        var visible = await ReadAsync<PaginatedResponse<StudentCourseResponse>>(student.GetAsync("/api/course/student"));
        Assert.Equal(created.Id, Assert.Single(visible.Data).Info?.Id);

        await ExpectAsync(SendAsync(owner, HttpMethod.Patch, url, csrf, [("enrollmentOpen", "true")]), HttpStatusCode.OK);
        for (var repeat = 0; repeat < 2; repeat++)
        {
            var unpublished = await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Post, url + "/unpublish", csrf));
            Assert.False(unpublished.IsPublished);
            Assert.True(unpublished.EnrollmentOpen);
        }
        await AssertDiscoveryAsync(student, created.Id, false);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(url + "/modules"), HttpStatusCode.NotFound);
        var summaries = await ReadAsync<JsonElement>(student.GetAsync("/api/course/student"));
        var unavailable = Assert.Single(summaries.GetProperty("data").EnumerateArray());
        Assert.Equal("unavailable", Assert.Single(unavailable.EnumerateObject()).Name);
        Assert.Equal(created.Id, unavailable.GetProperty("unavailable").GetProperty("id").GetString());

        await ExpectAsync(SendAsync(owner, HttpMethod.Post, url + "/publish", csrf), HttpStatusCode.OK);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.OK);
        var restored = await ReadAsync<PaginatedResponse<StudentCourseResponse>>(student.GetAsync("/api/course/student"));
        Assert.Equal(created.Id, Assert.Single(restored.Data).Info?.Id);
        await using var db = await api.OpenDbAsync();
        var saved = await db.Courses.SingleAsync(c => c.Id == rowId);
        Assert.Null(saved.DepartmentId);
        Assert.True(saved.EnrollmentOpen);
        Assert.Equal(api.Sqids.Decode(enrollment.Id)[0], (await db.Enrollments.SingleAsync(e => e.CourseId == rowId)).Id);
    }

    [Fact]
    public async Task ConcurrentDuplicateCreationAndRenameConflictDoNotPartiallySave()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var title = data.Course.Title + " Concurrent";
        var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            SendAsync(owner, HttpMethod.Post, CreateUrl, csrf, [("title", title)])));
        try
        {
            var saved = await ReadAsync<CourseSetResponse>(Task.FromResult(Assert.Single(attempts, r => r.IsSuccessStatusCode)));
            Track(data, saved);
            var rejected = Assert.Single(attempts, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal("course.duplicate_title", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        finally
        {
            foreach (var attempt in attempts) attempt.Dispose();
        }

        await ExpectAsync(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, csrf,
            [("title", title), ("description", "Must roll back")]), HttpStatusCode.Conflict);
        var persisted = await ReadAsync<CourseSetResponse>(owner.GetAsync(ListUrl + "/" + api.Encode(data.Course.Id)));
        Assert.Equal(data.Course.Title, persisted.Title);
        Assert.Equal(data.Course.Description, persisted.Description);
        Assert.True(persisted.IsPublished);
        Assert.False(persisted.EnrollmentOpen);
        await ExpectAsync(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, csrf,
            [("description", "Must be separate"), ("enrollmentOpen", "true")]), HttpStatusCode.BadRequest);

        await Task.WhenAll(
            ExpectAsync(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, csrf, [("description", "Concurrent details")]), HttpStatusCode.OK),
            ExpectAsync(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, csrf, [("enrollmentOpen", "true")]), HttpStatusCode.OK),
            ExpectAsync(SendAsync(owner, HttpMethod.Post, data.CourseUrl + "/unpublish", csrf), HttpStatusCode.OK));
        var concurrent = await ReadAsync<CourseSetResponse>(owner.GetAsync(ListUrl + "/" + persisted.Id));
        Assert.Equal("Concurrent details", concurrent.Description);
        Assert.True(concurrent.EnrollmentOpen);
        Assert.False(concurrent.IsPublished);

        Track(data, await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Post, CreateUrl, csrf,
            [("title", data.Course.Title + " concurrent")])));
        await using var db = await api.OpenDbAsync();
        Assert.Equal(1, await db.Courses.CountAsync(c => c.InstructorId == data.Owner.Id && c.Title == title));
    }

    [Fact]
    public async Task PatchPreservesOmittedFieldsAndExistingImageAndRejectsUploadsBeforeSaving()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var imageDirectory = Path.Combine(api.StorageRoot, "course-backgrounds");
        Directory.CreateDirectory(imageDirectory);
        var fileName = Guid.NewGuid().ToString("N") + ".png";
        var imagePath = Path.Combine(imageDirectory, fileName);
        await File.WriteAllBytesAsync(imagePath, [1]);
        var initialFiles = Directory.GetFiles(imageDirectory, "*", SearchOption.AllDirectories).Order().ToArray();
        long imageId;
        await using (var db = await api.OpenDbAsync())
        {
            var image = new FileAsset
            {
                UserId = data.Owner.Id, OriginalFileName = "background.png", StoragePath = "course-backgrounds/" + fileName,
                ContentType = "image/png", SizeInBytes = 1
            };
            db.FileAssets.Add(image);
            var course = await db.Courses.SingleAsync(c => c.Id == data.Course.Id);
            course.BackgroundFile = image;
            await db.SaveChangesAsync();
            imageId = image.Id;
            data.TrackFile(image.Id);
        }

        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var title = data.Course.Title + " Edited";
        var edited = await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, csrf, [("title", " " + title + " ")]));
        Assert.Equal(title, edited.Title);
        Assert.Equal(data.Course.Description, edited.Description);
        var cleared = await ReadAsync<CourseSetResponse>(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, csrf, [("description", "")]));
        Assert.Equal("", cleared.Description);
        Assert.Equal(title, cleared.Title);
        Assert.True(cleared.IsPublished);
        Assert.False(cleared.EnrollmentOpen);
        Assert.Equal(api.Encode(imageId), cleared.BackgroundFileId);

        await ExpectAsync(SendAsync(owner, HttpMethod.Post, CreateUrl, csrf, [("title", title + " Rejected")], image: true), HttpStatusCode.BadRequest);
        await ExpectAsync(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, csrf, [("title", title + " Rejected")], image: true), HttpStatusCode.BadRequest);
        Assert.Equal(cleared, await ReadAsync<CourseSetResponse>(owner.GetAsync(ListUrl + "/" + cleared.Id)));
        await using var fresh = await api.OpenDbAsync();
        Assert.Equal(1, await fresh.Courses.CountAsync(c => c.InstructorId == data.Owner.Id));
        Assert.Equal(imageId, (await fresh.FileAssets.SingleAsync(f => f.UserId == data.Owner.Id)).Id);
        Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(imagePath));
        Assert.Equal(initialFiles, Directory.GetFiles(imageDirectory, "*", SearchOption.AllDirectories).Order().ToArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("long-title")]
    [InlineData("long-description")]
    public async Task InvalidMetadataIsRejectedWithoutWriting(string? invalid)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        (string, string)[] fields = invalid switch
        {
            null => [("description", "Missing title")],
            "long-title" => [("title", new string('a', 201))],
            "long-description" => [("title", data.Course.Title + " New"), ("description", new string('a', 10001))],
            _ => [("title", invalid)]
        };
        await ExpectAsync(SendAsync(owner, HttpMethod.Post, CreateUrl, csrf, fields), HttpStatusCode.BadRequest);
        await ExpectAsync(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, csrf, [("title", "")]), HttpStatusCode.BadRequest);
        await using var db = await api.OpenDbAsync();
        Assert.Equal(data.Course.Title, (await db.Courses.SingleAsync(c => c.InstructorId == data.Owner.Id)).Title);
    }

    [Fact]
    public async Task RoleOwnershipDeletionAndAntiforgeryGateCourseManagement()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var adminUser = await data.AddAdminAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var admin = await data.LoginAsync(adminUser);
        using var unrelated = await data.LoginAsync(data.OtherInstructor);
        using var anonymous = api.CreateClient();
        var (ownerToken, studentToken, adminToken, unrelatedToken) =
            (await CsrfAsync(owner), await CsrfAsync(student), await CsrfAsync(admin), await CsrfAsync(unrelated));
        var detail = ListUrl + "/" + api.Encode(data.Course.Id);
        foreach (var (client, token, expected) in new[]
        {
            (anonymous, (string?)null, HttpStatusCode.Unauthorized),
            (student, studentToken, HttpStatusCode.Forbidden),
            (unrelated, unrelatedToken, HttpStatusCode.NotFound),
            (admin, adminToken, HttpStatusCode.NotFound)
        })
        {
            await ExpectAsync(client.GetAsync(detail), expected);
            await ExpectAsync(SendAsync(client, HttpMethod.Patch, data.CourseUrl, token, [("title", "Denied")]), expected);
            await ExpectAsync(SendAsync(client, HttpMethod.Post, data.CourseUrl + "/publish", token), expected);
            await ExpectAsync(SendAsync(client, HttpMethod.Post, data.CourseUrl + "/unpublish", token), expected);
        }
        await ExpectAsync(SendAsync(anonymous, HttpMethod.Post, CreateUrl, null, [("title", "Denied")]), HttpStatusCode.Unauthorized);
        await ExpectAsync(SendAsync(student, HttpMethod.Post, CreateUrl, studentToken, [("title", "Denied")]), HttpStatusCode.Forbidden);
        foreach (var token in new string?[] { null, "invalid" })
        {
            await ExpectAsync(SendAsync(owner, HttpMethod.Post, CreateUrl, token, [("title", "Denied")]), HttpStatusCode.BadRequest);
            await ExpectAsync(SendAsync(owner, HttpMethod.Patch, data.CourseUrl, token, [("title", "Denied")]), HttpStatusCode.BadRequest);
            await ExpectAsync(SendAsync(owner, HttpMethod.Post, data.CourseUrl + "/unpublish", token), HttpStatusCode.BadRequest);
        }

        var adminCourse = await ReadAsync<CourseSetResponse>(SendAsync(admin, HttpMethod.Post, CreateUrl, adminToken, [("title", data.Course.Title + " Admin")]));
        Track(data, adminCourse);
        await ExpectAsync(admin.GetAsync(ListUrl + "/" + adminCourse.Id), HttpStatusCode.OK);
        await ExpectAsync(SendAsync(admin, HttpMethod.Patch, CreateUrl + "/" + adminCourse.Id, adminToken,
            [("description", "Admin-owned description")]), HttpStatusCode.OK);
        await ExpectAsync(SendAsync(admin, HttpMethod.Post, CreateUrl + "/" + adminCourse.Id + "/publish", adminToken), HttpStatusCode.OK);

        await using (var db = await api.OpenDbAsync())
        {
            var stored = await db.Courses.SingleAsync(c => c.Id == data.Course.Id);
            Assert.Equal(data.Course.Title, stored.Title);
            Assert.True(stored.IsPublished);
            db.Courses.Remove(stored);
            await db.SaveChangesAsync();
        }
        foreach (var id in new[] { api.Encode(0), api.Encode(data.Course.Id) })
        {
            await ExpectAsync(owner.GetAsync(ListUrl + "/" + id), HttpStatusCode.NotFound);
            await ExpectAsync(SendAsync(owner, HttpMethod.Patch, CreateUrl + "/" + id, ownerToken, [("description", "Denied")]), HttpStatusCode.NotFound);
            await ExpectAsync(SendAsync(owner, HttpMethod.Post, CreateUrl + "/" + id + "/publish", ownerToken), HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task RetiredRoutesAreUnreachableAndPreserveCourseStructure()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var studentCsrf = await CsrfAsync(student);
        var module = api.Encode(data.MainModule.Id);
        var activity = api.Encode(data.FirstActivity.Id);
        var assignment = api.Encode(data.SecondActivity.Id);
        var course = api.Encode(data.Course.Id);
        var routes = new (HttpMethod Method, string Url)[]
        {
            (HttpMethod.Delete, data.CourseUrl), (HttpMethod.Post, data.ModulesUrl),
            (HttpMethod.Put, "/api/module/" + module), (HttpMethod.Delete, "/api/module/" + module),
            (HttpMethod.Post, $"/api/module/publish/{module}?courseId={course}"),
            (HttpMethod.Post, $"/api/module/unpublish/{module}?courseId={course}"),
            (HttpMethod.Post, $"/api/module/reorder/{module}?orderIndex=0"),
            (HttpMethod.Post, $"/api/lesson/{module}"), (HttpMethod.Put, $"/api/lesson/{activity}"),
            (HttpMethod.Post, $"/api/lesson/{activity}/set-publish"),
            (HttpMethod.Delete, $"/api/activity/{activity}"), (HttpMethod.Post, $"/api/activity/{activity}/reorder?orderIndex=0"),
            (HttpMethod.Post, $"/api/assignment/{module}"), (HttpMethod.Put, $"/api/assignment/{assignment}"),
            (HttpMethod.Post, $"/api/assignment/{assignment}/set-publish"),
            (HttpMethod.Post, $"/api/assessments/{module}"), (HttpMethod.Put, $"/api/assessments/{activity}"),
            (HttpMethod.Post, $"/api/assessments/{activity}/set-publish")
        };
        foreach (var (method, url) in routes)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            if (method != HttpMethod.Delete) request.Content = JsonContent.Create(new { title = "Retired route", orderIndex = 0, isPublished = false });
            using var response = await owner.SendAsync(request);
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
                $"{method} {url} unexpectedly returned {(int)response.StatusCode}.");
        }
        await ExpectAsync(student.GetAsync($"/api/activity/{activity}/progress"), HttpStatusCode.NotFound);
        await ExpectAsync(SendAsync(student, HttpMethod.Post, $"/api/activity/{activity}/complete", studentCsrf), HttpStatusCode.NotFound);

        await using var db = await api.OpenDbAsync();
        Assert.False((await db.Courses.IgnoreQueryFilters().SingleAsync(c => c.Id == data.Course.Id)).IsDeleted);
        var modules = await db.CourseModules.IgnoreQueryFilters().Where(m => m.CourseId == data.Course.Id).ToListAsync();
        Assert.Equal(4, modules.Count);
        var storedModule = Assert.Single(modules, m => m.Id == data.MainModule.Id);
        Assert.False(storedModule.IsDeleted);
        Assert.Equal(data.MainModule.OrderIndex, storedModule.OrderIndex);
        Assert.Equal(data.MainModule.IsPublished, storedModule.IsPublished);
        var activities = await db.CourseActivities.IgnoreQueryFilters().Where(a => a.ModuleId == data.MainModule.Id).ToListAsync();
        Assert.Equal(4, activities.Count);
        var storedActivity = Assert.Single(activities, a => a.Id == data.FirstActivity.Id);
        Assert.False(storedActivity.IsDeleted);
        Assert.Equal(data.FirstActivity.OrderIndex, storedActivity.OrderIndex);
        Assert.Equal(data.FirstActivity.IsPublished, storedActivity.IsPublished);
        Assert.Equal(WorkspaceData.LessonMarkdown, (await db.Lessons.SingleAsync(l => l.ActivityId == storedActivity.Id)).ContentMarkdown);
        Assert.False(await db.ActivityProgress.AnyAsync(p => p.ActivityId == storedActivity.Id));
    }

    private long Track(WorkspaceData data, CourseSetResponse course)
    {
        var id = Assert.Single(api.Sqids.Decode(course.Id));
        data.TrackCourse(id);
        return id;
    }

    private static async Task AssertDiscoveryAsync(HttpClient student, string id, bool visible)
    {
        var explore = await ReadAsync<ExploreCourseResponse>(student.GetAsync("/api/course/explore"));
        Assert.Equal(visible, explore.WithoutDepartment.Any(c => c.Id == id));
        if (!visible)
            Assert.DoesNotContain(explore.Featured.Concat(explore.Recent).Concat(explore.ByDepartment.Values.SelectMany(c => c)), c => c.Id == id);
    }

    internal static async Task<string> CsrfAsync(HttpClient client)
    {
        var response = await ReadAsync<JsonElement>(client.GetAsync("/api/antiforgery/token"));
        return response.GetProperty("token").GetString()!;
    }

    internal static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, string? csrf, (string Key, string Value)[]? fields = null, bool image = false)
    {
        using var request = new HttpRequestMessage(method, url);
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        if (fields is not null)
        {
            var content = new MultipartFormDataContent();
            foreach (var field in fields) content.Add(new StringContent(field.Value), field.Key);
            if (image) content.Add(new ByteArrayContent([1, 2, 3]), "backgroundFile", "test.png");
            request.Content = content;
        }
        return await client.SendAsync(request);
    }

    internal static async Task<T> ReadAsync<T>(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>());
    }

    internal static async Task ExpectAsync(Task<HttpResponseMessage> request, HttpStatusCode status)
    {
        using var response = await request;
        Assert.True(response.StatusCode == status,
            $"{response.RequestMessage?.RequestUri}: expected {(int)status}, got {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }
}
