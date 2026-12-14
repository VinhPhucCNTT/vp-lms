using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class LessonAttachmentTests(WorkspaceApiFactory api)
{
    private static readonly byte[] Payload = [0, 13, 10, 127, 255];

    [Fact]
    public async Task DraftAndPublishedLessonsRetainBlankMarkdownAndRecoverSavedAndRemovedAttachments()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync(); // Enrollment is already closed.
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await TokenAsync(owner);
        var lesson = data.LessonUrl(data.FirstActivity);
        var manage = Manage(data.FirstActivity);
        using var edit = await SendAsync(owner, HttpMethod.Put, lesson, token, JsonContent.Create(new LessonEditRequest("Files", "")));
        edit.EnsureSuccessStatusCode();
        await SetPublishedAsync(owner, lesson, token, false);
        var operation = Guid.NewGuid();
        Assert.Equal("absent", (await RecoveryAsync(owner, manage, operation)).State);
        var saved = await ReadUploadAsync(await UploadAsync(owner, manage, operation, token));
        Assert.Equal(new LessonAttachmentRecoveryResponse("saved", saved), await RecoveryAsync(owner, manage, operation));
        Assert.Equal(saved, Assert.Single((await owner.GetFromJsonAsync<LessonAttachmentResponse[]>(manage))!));
        var resource = $"{lesson}/attachments/{saved.Id}";
        await AssertDownloadAsync(owner, resource);
        await ExpectStatusAsync(student.GetAsync(lesson), HttpStatusCode.NotFound);
        await ExpectStatusAsync(student.GetAsync(resource), HttpStatusCode.NotFound);

        await SetPublishedAsync(owner, lesson, token, true);
        using var detail = await student.GetAsync(lesson);
        detail.EnsureSuccessStatusCode();
        Assert.True(detail.Headers.CacheControl is { Private: true, NoStore: true });
        var info = (await detail.Content.ReadFromJsonAsync<LessonResponse>())!.Info;
        Assert.Equal("", info.ContentMarkdown);
        Assert.Equal(saved, Assert.Single(info.Attachments));
        await AssertDownloadAsync(student, resource);
        var second = await ReadUploadAsync(await UploadAsync(owner, manage, Guid.NewGuid(), token, "lesson.TXT"));
        Assert.NotEqual(saved.Id, second.Id); // Duplicate display names are valid.

        await SetPublishedAsync(owner, lesson, token, false);
        await ExpectStatusAsync(student.GetAsync(resource), HttpStatusCode.NotFound);
        await SetPublishedAsync(owner, lesson, token, true);
        await AssertDownloadAsync(student, resource);

        await using var db = await api.OpenDbAsync();
        var fileId = Assert.Single(api.Sqids.Decode(saved.Id));
        var path = Path.Combine(api.StorageRoot, await db.FileAssets.Where(f => f.Id == fileId).Select(f => f.StoragePath).SingleAsync());
        await ExpectStatusAsync(SendAsync(owner, HttpMethod.Delete, $"{manage}/{saved.Id}", token), HttpStatusCode.NoContent);
        await ExpectStatusAsync(SendAsync(owner, HttpMethod.Delete, $"{manage}/{saved.Id}", token), HttpStatusCode.NoContent);
        Assert.False(File.Exists(path));
        await ExpectStatusAsync(student.GetAsync(resource), HttpStatusCode.NotFound);
        await ExpectStatusAsync(owner.GetAsync(resource), HttpStatusCode.NotFound);
        await ExpectStatusAsync(student.GetAsync($"/api/file/{saved.Id}"), HttpStatusCode.NotFound);
        Assert.Equal("removed", (await RecoveryAsync(owner, manage, operation)).State);
        await ExpectStatusAsync(UploadAsync(owner, manage, operation, token), HttpStatusCode.Conflict);
        var retained = await db.LessonAttachments.IgnoreQueryFilters().Include(a => a.File).SingleAsync(a => a.FileAssetId == fileId);
        Assert.True(retained.IsDeleted && retained.File.IsDeleted);
        Assert.Equal(operation, retained.UploadOperationId);
        Assert.NotNull(retained.File.Sha256Hash);
        Assert.Equal(second, Assert.Single((await student.GetFromJsonAsync<LessonResponse>(lesson))!.Info.Attachments));
    }

    [Fact]
    public async Task RolesOwnershipExactPairAndAntiforgeryAreEnforced()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var admin = await data.LoginAsync(await data.AddAdminAsync());
        using var student = await data.LoginAsync(data.Student);
        using var unenrolled = await data.LoginAsync(data.Unenrolled);
        using var anonymous = api.CreateClient();
        var ownerToken = await TokenAsync(owner);
        var operation = Guid.NewGuid();
        var lesson = data.LessonUrl(data.FirstActivity);
        var manage = Manage(data.FirstActivity);
        await ExpectStatusAsync(UploadAsync(owner, manage, operation, null), HttpStatusCode.BadRequest);
        await ExpectStatusAsync(UploadAsync(owner, manage, operation, ownerToken, secondFile: true), HttpStatusCode.BadRequest);
        await ExpectStatusAsync(UploadAsync(owner, manage, Guid.Empty, ownerToken), HttpStatusCode.BadRequest);
        await ExpectStatusAsync(UploadAsync(owner, manage, operation, ownerToken, "bad.html"), HttpStatusCode.BadRequest);
        await ExpectStatusAsync(UploadAsync(owner, manage, operation, ownerToken, bytes: []), HttpStatusCode.BadRequest);
        Assert.Empty((await owner.GetFromJsonAsync<LessonAttachmentResponse[]>(manage))!);
        var saved = await ReadUploadAsync(await UploadAsync(owner, manage, operation, ownerToken));
        var resource = $"{lesson}/attachments/{saved.Id}";
        foreach (var unrelated in new[] { other, admin })
        {
            var token = await TokenAsync(unrelated);
            await ExpectStatusAsync(unrelated.GetAsync(manage), HttpStatusCode.NotFound);
            await ExpectStatusAsync(unrelated.GetAsync($"{manage}/uploads/{operation}"), HttpStatusCode.NotFound);
            await ExpectStatusAsync(UploadAsync(unrelated, manage, operation, token), HttpStatusCode.NotFound);
            await ExpectStatusAsync(SendAsync(unrelated, HttpMethod.Delete, $"{manage}/{saved.Id}", token), HttpStatusCode.NotFound);
            await ExpectStatusAsync(unrelated.GetAsync(resource), HttpStatusCode.NotFound);
        }
        await ExpectStatusAsync(unenrolled.GetAsync(resource), HttpStatusCode.NotFound);
        await ExpectStatusAsync(student.GetAsync(manage), HttpStatusCode.Forbidden);
        await ExpectStatusAsync(UploadAsync(student, manage, operation, await TokenAsync(student)), HttpStatusCode.Forbidden);
        await ExpectStatusAsync(anonymous.GetAsync(resource), HttpStatusCode.Unauthorized);
        await ExpectStatusAsync(anonymous.GetAsync(manage), HttpStatusCode.Unauthorized);
        await ExpectStatusAsync(SendAsync(owner, HttpMethod.Delete, $"{manage}/{saved.Id}", null), HttpStatusCode.BadRequest);

        await using var db = await api.OpenDbAsync();
        var sibling = new CourseActivity
        {
            ModuleId = data.MainModule.Id, OrderIndex = 99, Title = "Sibling", Type = ActivityType.Lesson,
            IsPublished = true, Lesson = new Lesson { ContentMarkdown = "" }
        };
        db.CourseActivities.Add(sibling);
        await db.SaveChangesAsync();
        await ExpectStatusAsync(student.GetAsync($"{data.LessonUrl(sibling)}/attachments/{saved.Id}"), HttpStatusCode.NotFound);
        await ExpectStatusAsync(SendAsync(owner, HttpMethod.Delete, $"{Manage(sibling)}/{saved.Id}", ownerToken), HttpStatusCode.NotFound);
        await AssertDownloadAsync(student, resource);
    }

    [Theory]
    [InlineData("course unpublished", false)]
    [InlineData("module unpublished", false)]
    [InlineData("course deleted", true)]
    [InlineData("module deleted", true)]
    [InlineData("activity deleted", true)]
    [InlineData("lesson deleted", true)]
    [InlineData("enrollment deleted", false)]
    public async Task DetailAndDownloadShareCurrentAuthorization(string change, bool alsoHidesFromOwner)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var lesson = data.LessonUrl(data.FirstActivity);
        var manage = Manage(data.FirstActivity);
        var operation = Guid.NewGuid();
        var token = await TokenAsync(owner);
        var saved = await ReadUploadAsync(await UploadAsync(owner, manage, operation, token));
        await using var db = await api.OpenDbAsync();
        var row = await db.Lessons.Include(l => l.Activity.Module.Course.Enrollments)
            .SingleAsync(l => l.ActivityId == data.FirstActivity.Id);
        switch (change)
        {
            case "course unpublished": row.Activity.Module.Course.IsPublished = false; break;
            case "module unpublished": row.Activity.Module.IsPublished = false; break;
            case "course deleted": row.Activity.Module.Course.IsDeleted = true; break;
            case "module deleted": row.Activity.Module.IsDeleted = true; break;
            case "activity deleted": row.Activity.IsDeleted = true; break;
            case "lesson deleted": row.IsDeleted = true; break;
            case "enrollment deleted": Assert.Single(row.Activity.Module.Course.Enrollments).IsDeleted = true; break;
        }
        await db.SaveChangesAsync();
        var resource = $"{lesson}/attachments/{saved.Id}";
        await ExpectStatusAsync(student.GetAsync(lesson), HttpStatusCode.NotFound);
        await ExpectStatusAsync(student.GetAsync(resource), HttpStatusCode.NotFound);
        if (alsoHidesFromOwner)
        {
            await ExpectStatusAsync(owner.GetAsync(lesson), HttpStatusCode.NotFound);
            await ExpectStatusAsync(owner.GetAsync(resource), HttpStatusCode.NotFound);
            await ExpectStatusAsync(owner.GetAsync(manage), HttpStatusCode.NotFound);
            await ExpectStatusAsync(owner.GetAsync($"{manage}/uploads/{operation}"), HttpStatusCode.NotFound);
            await ExpectStatusAsync(UploadAsync(owner, manage, Guid.NewGuid(), token), HttpStatusCode.NotFound);
            await ExpectStatusAsync(SendAsync(owner, HttpMethod.Delete, $"{manage}/{saved.Id}", token), HttpStatusCode.NotFound);
        }
        else
        {
            await AssertDownloadAsync(owner, resource);
        }
    }

    [Fact]
    public async Task GenericFilesRejectPrivatePathsAndHistoricalLinksAndScopedDownloadsRequirePrivateBytes()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var anonymous = api.CreateClient();
        using var student = await data.LoginAsync(data.Student);
        var manage = Manage(data.FirstActivity);
        var token = await TokenAsync(owner);
        var saved = await ReadUploadAsync(await UploadAsync(owner, manage, Guid.NewGuid(), token));
        var fileId = Assert.Single(api.Sqids.Decode(saved.Id));
        var resource = $"{data.LessonUrl(data.FirstActivity)}/attachments/{saved.Id}";
        var generic = $"/api/file/{saved.Id}";
        await ExpectStatusAsync(anonymous.GetAsync(generic), HttpStatusCode.NotFound);
        await ExpectStatusAsync(owner.GetAsync(generic), HttpStatusCode.NotFound);

        await using var db = await api.OpenDbAsync();
        var link = await db.LessonAttachments.Include(a => a.File).SingleAsync(a => a.FileAssetId == fileId);
        var privatePath = Path.Combine(api.StorageRoot, link.File.StoragePath);
        var unlinked = new FileAsset
        {
            UserId = data.Owner.Id, StoragePath = link.File.StoragePath, OriginalFileName = "unlinked.txt",
            ContentType = "text/plain", SizeInBytes = Payload.Length
        };
        db.FileAssets.Add(unlinked);
        await db.SaveChangesAsync();
        await ExpectStatusAsync(anonymous.GetAsync($"/api/file/{api.Encode(unlinked.Id)}"), HttpStatusCode.NotFound);
        await ExpectStatusAsync(owner.GetAsync($"/api/file/{api.Encode(unlinked.Id)}"), HttpStatusCode.NotFound);

        var publicPath = $"avatars/{Guid.NewGuid():N}.txt";
        var destination = Path.Combine(api.StorageRoot, publicPath);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(privatePath, destination);
        await ExpectStatusAsync(owner.GetAsync(resource), HttpStatusCode.NotFound); // Bytes missing.
        link.File.StoragePath = "lesson-attachments/../" + publicPath;
        await db.SaveChangesAsync();
        await ExpectStatusAsync(owner.GetAsync(resource), HttpStatusCode.NotFound);
        await ExpectStatusAsync(anonymous.GetAsync(generic), HttpStatusCode.NotFound);

        link.File.StoragePath = publicPath;
        await db.SaveChangesAsync();
        Assert.Empty((await student.GetFromJsonAsync<LessonResponse>(data.LessonUrl(data.FirstActivity)))!.Info.Attachments);
        await ExpectStatusAsync(student.GetAsync(resource), HttpStatusCode.NotFound);
        await ExpectStatusAsync(anonymous.GetAsync(generic), HttpStatusCode.NotFound);

        link.IsDeleted = true; // File row remains live despite historical association.
        await db.SaveChangesAsync();
        await ExpectStatusAsync(anonymous.GetAsync(generic), HttpStatusCode.NotFound);
        await ExpectStatusAsync(owner.GetAsync(generic), HttpStatusCode.NotFound);
        Assert.True(File.Exists(destination));
    }

    [Fact]
    public async Task RemovalProtectsUnexpectedFeatureReferencesAndSharedPhysicalPaths()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var manage = Manage(data.FirstActivity);
        var token = await TokenAsync(owner);
        var saved = await ReadUploadAsync(await UploadAsync(owner, manage, Guid.NewGuid(), token));
        var fileId = Assert.Single(api.Sqids.Decode(saved.Id));
        await using var db = await api.OpenDbAsync();
        var course = await db.Courses.SingleAsync(c => c.Id == data.Course.Id);
        course.BackgroundFileId = fileId;
        await db.SaveChangesAsync();
        await ExpectStatusAsync(SendAsync(owner, HttpMethod.Delete, $"{manage}/{saved.Id}", token), HttpStatusCode.NotFound);
        Assert.True(await db.FileAssets.AnyAsync(f => f.Id == fileId));
        course.BackgroundFileId = null;
        var path = await db.FileAssets.Where(f => f.Id == fileId).Select(f => f.StoragePath).SingleAsync();
        db.FileAssets.Add(new FileAsset
        {
            UserId = data.Owner.Id, StoragePath = path.Replace('/', '\\'), OriginalFileName = "duplicate.txt",
            SizeInBytes = Payload.Length, ContentType = "text/plain"
        });
        await db.SaveChangesAsync();
        await ExpectStatusAsync(SendAsync(owner, HttpMethod.Delete, $"{manage}/{saved.Id}", token), HttpStatusCode.NoContent);
        Assert.True(File.Exists(Path.Combine(api.StorageRoot, path)));
        await ExpectStatusAsync(owner.GetAsync($"{data.LessonUrl(data.FirstActivity)}/attachments/{saved.Id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ConcurrentUploadsReserveOneOperationAndEnforceQuotaWithReplayAndRemoval()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var pathsBefore = PrivateFiles();
        using var owner = await data.LoginAsync(data.Owner);
        var manage = Manage(data.FirstActivity);
        var token = await TokenAsync(owner);
        var operation = Guid.NewGuid();
        var same = await Task.WhenAll(UploadAsync(owner, manage, operation, token), UploadAsync(owner, manage, operation, token));
        var original = await ReadUploadAsync(same[0]);
        Assert.Equal(original, await ReadUploadAsync(same[1]));
        for (var i = 1; i < 4; i++)
            await ReadUploadAsync(await UploadAsync(owner, manage, Guid.NewGuid(), token));

        var operations = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var last = await Task.WhenAll(operations.Select(id => UploadAsync(owner, manage, id, token)));
        var winner = Array.FindIndex(last, r => r.IsSuccessStatusCode);
        Assert.InRange(winner, 0, 1);
        var lastSaved = await ReadUploadAsync(last[winner]);
        using (var denied = last[1 - winner])
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal(lastSaved, await ReadUploadAsync(await UploadAsync(owner, manage, operations[winner], token)));
        await ExpectStatusAsync(UploadAsync(owner, manage, operations[winner], token, bytes: [1, 2, 3, 4, 5]), HttpStatusCode.Conflict);
        Assert.Equal(5, (await owner.GetFromJsonAsync<LessonAttachmentResponse[]>(manage))!.Length);

        var next = Guid.NewGuid();
        var upload = UploadAsync(owner, manage, next, token);
        var remove = SendAsync(owner, HttpMethod.Delete, $"{manage}/{original.Id}", token);
        using var uploaded = await upload;
        await ExpectStatusAsync(remove, HttpStatusCode.NoContent);
        Assert.Contains(uploaded.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
        if (!uploaded.IsSuccessStatusCode)
            await ReadUploadAsync(await UploadAsync(owner, manage, next, token));
        await ExpectStatusAsync(UploadAsync(owner, manage, operation, token), HttpStatusCode.Conflict);
        Assert.Equal(5, (await owner.GetFromJsonAsync<LessonAttachmentResponse[]>(manage))!.Length);
        await using var db = await api.OpenDbAsync();
        Assert.Equal(6, await db.FileAssets.IgnoreQueryFilters().CountAsync(f => f.UserId == data.Owner.Id));
        Assert.Equal(5, PrivateFiles().Except(pathsBefore).Count());
    }

    [Fact]
    public async Task RejectedAssociationRollsBackTheAssetAndCleansStagedBytes()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var pathsBefore = PrivateFiles();
        await using var db = await api.OpenDbAsync();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE lesson_attachments ADD CONSTRAINT lesson_test_reject_upload CHECK (false) NOT VALID");
        try
        {
            var operation = Guid.NewGuid();
            var manage = Manage(data.FirstActivity);
            await ExpectStatusAsync(UploadAsync(owner, manage, operation, await TokenAsync(owner)), HttpStatusCode.InternalServerError);
            Assert.Equal("absent", (await RecoveryAsync(owner, manage, operation)).State);
            Assert.False(await db.FileAssets.IgnoreQueryFilters().AnyAsync(f => f.UserId == data.Owner.Id));
            Assert.Equal(pathsBefore, PrivateFiles());
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE lesson_attachments DROP CONSTRAINT lesson_test_reject_upload");
        }
    }

    [Fact]
    public async Task LostCommitAcknowledgmentKeepsBytesAndRecoveryFindsCommittedState()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var interrupt = new InterruptCommitAcknowledgment();
        await using var host = api.WithInterceptor(interrupt);
        using var owner = await api.LoginAsync(data.Owner.Email, WorkspaceData.Password, host.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new("https://localhost"), AllowAutoRedirect = false }));
        var manage = Manage(data.FirstActivity);
        var lesson = data.LessonUrl(data.FirstActivity);
        var token = await TokenAsync(owner);
        var operation = Guid.NewGuid();
        interrupt.Armed = true;
        await ExpectStatusAsync(UploadAsync(owner, manage, operation, token), HttpStatusCode.InternalServerError);
        var recovered = await RecoveryAsync(owner, manage, operation);
        Assert.Equal("saved", recovered.State);
        var saved = Assert.IsType<LessonAttachmentResponse>(recovered.Attachment);
        await AssertDownloadAsync(owner, $"{lesson}/attachments/{saved.Id}");
        Assert.Equal(saved, await ReadUploadAsync(await UploadAsync(owner, manage, operation, token)));
        await using var db = await api.OpenDbAsync();
        var fileId = Assert.Single(api.Sqids.Decode(saved.Id));
        var path = Path.Combine(api.StorageRoot, await db.FileAssets.Where(f => f.Id == fileId).Select(f => f.StoragePath).SingleAsync());

        interrupt.Armed = true;
        await ExpectStatusAsync(SendAsync(owner, HttpMethod.Delete, $"{manage}/{saved.Id}", token), HttpStatusCode.InternalServerError);
        Assert.True(File.Exists(path));
        Assert.Equal("removed", (await RecoveryAsync(owner, manage, operation)).State);
        await ExpectStatusAsync(owner.GetAsync($"{lesson}/attachments/{saved.Id}"), HttpStatusCode.NotFound);
        await ExpectStatusAsync(owner.GetAsync($"/api/file/{saved.Id}"), HttpStatusCode.NotFound);
        await ExpectStatusAsync(SendAsync(owner, HttpMethod.Delete, $"{manage}/{saved.Id}", token), HttpStatusCode.NoContent);
    }

    private string Manage(CourseActivity activity) => $"/api/lesson/instructor/{api.Encode(activity.Id)}/attachments";

    private string[] PrivateFiles()
    {
        var path = Path.Combine(api.StorageRoot, "lesson-attachments");
        return Directory.Exists(path) ? Directory.GetFiles(path, "*", SearchOption.AllDirectories).Order().ToArray() : [];
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string manage, Guid operation, string? token,
        string name = "lesson.TXT", byte[]? bytes = null, bool secondFile = false)
    {
        var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(bytes ?? Payload);
        content.Headers.ContentType = new("text/html");
        form.Add(content, "file", name);
        if (secondFile)
            form.Add(new ByteArrayContent(Payload), "extra", "extra.txt");
        return SendAsync(client, HttpMethod.Put, $"{manage}/uploads/{operation}", token, form);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? token,
        HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        if (token is not null)
            request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static async Task<LessonAttachmentResponse> ReadUploadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<LessonAttachmentResponse>())!;
        }
    }

    private static async Task<LessonAttachmentRecoveryResponse> RecoveryAsync(HttpClient client, string manage, Guid operation) =>
        (await client.GetFromJsonAsync<LessonAttachmentRecoveryResponse>($"{manage}/uploads/{operation}"))!;

    private static Task SetPublishedAsync(HttpClient client, string lesson, string token, bool published) =>
        ExpectStatusAsync(SendAsync(client, HttpMethod.Post, lesson + "/set-publish", token,
            JsonContent.Create(new LessonPublicationRequest(published))), HttpStatusCode.OK);

    private static async Task AssertDownloadAsync(HttpClient client, string url)
    {
        using var download = await client.GetAsync(url);
        download.EnsureSuccessStatusCode();
        Assert.Equal(Payload, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("lesson.TXT", download.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.True(download.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal("nosniff", Assert.Single(download.Headers.GetValues("X-Content-Type-Options")));
    }

    private static async Task ExpectStatusAsync(Task<HttpResponseMessage> response, HttpStatusCode expected)
    {
        using var result = await response;
        Assert.Equal(expected, result.StatusCode);
    }

    private static async Task<string> TokenAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/antiforgery/token")).GetProperty("token").GetString()!;

    private sealed class InterruptCommitAcknowledgment : DbTransactionInterceptor
    {
        internal bool Armed { get; set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                Armed = false;
                throw new IOException("Simulated loss of acknowledgment after the database committed.");
            }
            return Task.CompletedTask;
        }
    }
}
