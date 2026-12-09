using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class AssignmentFileParticipationTests(WorkspaceApiFactory api)
{
    private static readonly byte[] Payload = [0, 10, 128, 255];

    [Fact]
    public async Task ModulePublicationHidesAndRestoresDraftAttachment()
    {
        await using var data = new WorkspaceData(api);
        await SeedAsync(data);
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var assignment = AssignmentUrl(data);
        using var upload = await UploadAsync(student, assignment, await TokenAsync(student), "Review.txt");
        upload.EnsureSuccessStatusCode();
        var attachment = (await upload.Content.ReadFromJsonAsync<AssignmentFileResponse>())!;
        var file = FileUrl(attachment.FileInfo.Id);
        var csrf = await TokenAsync(owner);
        var module = api.Encode(data.MainModule.Id);

        await InstructorModuleManagementTests.PublishAsync(owner, csrf, module, false);
        await AssertNotFoundAsync(student, assignment + "/submission/student-self");
        await AssertNotFoundAsync(student, file);
        await InstructorModuleManagementTests.PublishAsync(owner, csrf, module, true);
        var draft = await OwnAsync(student, assignment);
        Assert.Equal("not-submitted", draft.Status);
        Assert.Equal(attachment.FileInfo.Id, Assert.Single(draft.Files).Id);
        Assert.Equal(Payload, await student.GetByteArrayAsync(file));
    }

    [Theory]
    [InlineData(SubmissionType.File, null)]
    [InlineData(SubmissionType.Both, null)]
    [InlineData(SubmissionType.Both, "Combined answer")]
    public async Task DraftAttachmentsAndFinalStateSurviveReopening(SubmissionType type, string? text)
    {
        await using var data = new WorkspaceData(api);
        await SeedAsync(data, type);
        using var student = await data.LoginAsync(data.Student);
        var url = AssignmentUrl(data);
        var token = await TokenAsync(student);
        using var upload = await UploadAsync(student, url, token, "Review.TXT");
        upload.EnsureSuccessStatusCode();
        var attachment = (await upload.Content.ReadFromJsonAsync<AssignmentFileResponse>())!;
        Assert.Equal(api.Encode(data.SecondActivity.Id), attachment.ActivityId);

        using var reopened = await data.LoginAsync(data.Student);
        var draft = await OwnAsync(reopened, url);
        Assert.Equal("not-submitted", draft.Status);
        Assert.Equal(attachment.FileInfo.Id, Assert.Single(draft.Files).Id);
        Assert.Null(draft.SubmittedOn);

        var submitted = await ReadSuccessAsync(await SubmitAsync(student, url, token, text));
        Assert.Equal("submitted", submitted.Status);
        Assert.Equal(text, submitted.SubmissionText);
        Assert.Equal(attachment.FileInfo.Id, Assert.Single(submitted.Files).Id);
        var repeated = await ReadSuccessAsync(await SubmitAsync(student, url, token, "replacement text"));
        var persisted = await OwnAsync(reopened, url);
        Assert.Equal(persisted.SubmittedOn, repeated.SubmittedOn);
        Assert.Equal(text, persisted.SubmissionText);
        Assert.Equal(text, repeated.SubmissionText);
        Assert.Equal(attachment.FileInfo.Id, Assert.Single(persisted.Files).Id);
        using var late = await UploadAsync(student, url, token);
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
    }

    [Theory]
    [InlineData(SubmissionType.File, null)]
    [InlineData(SubmissionType.Both, " ")]
    [InlineData(SubmissionType.File, "wrong kind of submission")]
    public async Task InvalidFinalSubmissionsDoNotCreateDrafts(SubmissionType type, string? text)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data, type);
        using var student = await data.LoginAsync(data.Student);
        using var response = await SubmitAsync(student, AssignmentUrl(data), await TokenAsync(student), text);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNoWritesAsync(data, assignment.Id);
    }

    [Theory]
    [InlineData("extension", SubmissionType.Both, "report.exe", 4, "extension")]
    [InlineData("size", SubmissionType.Both, "report.txt", 4096, "too large")]
    [InlineData("mode", SubmissionType.Text, "report.txt", 4, "does not accept files")]
    [InlineData("future", SubmissionType.File, "report.txt", 4, "not available yet")]
    [InlineData("closed", SubmissionType.File, "report.txt", 4, "closed for submissions")]
    public async Task InvalidUploadsDoNotCreateDrafts(string reason, SubmissionType type, string filename, int bytes, string error)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data, type, reason);
        using var student = await data.LoginAsync(data.Student);
        using var response = await UploadAsync(student, AssignmentUrl(data), await TokenAsync(student), filename, new byte[bytes]);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(error, await response.Content.ReadAsStringAsync());
        await AssertNoWritesAsync(data, assignment.Id);
    }

    [Theory]
    [InlineData("neither")]
    [InlineData("cookie only")]
    [InlineData("header only")]
    [InlineData("invalid")]
    [InlineData("mismatched")]
    public async Task InvalidMultipartAntiforgeryPairIsRejectedWithoutWrites(string scenario)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data);
        using var student = await data.LoginAsync(data.Student);
        using var noCookie = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        var client = scenario is "neither" or "header only" ? noCookie : student;
        var header = scenario switch
        {
            "header only" => token,
            "invalid" => "invalid-token",
            "mismatched" => await TokenAsync(noCookie),
            _ => null
        };

        using var response = await UploadAsync(client, AssignmentUrl(data), header);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNoWritesAsync(data, assignment.Id);
    }

    [Fact]
    public async Task FailedLaterUploadsPreserveSavedAttachmentsAndEnforceCount()
    {
        await using var data = new WorkspaceData(api);
        await SeedAsync(data, maxFiles: 1);
        using var student = await data.LoginAsync(data.Student);
        var url = AssignmentUrl(data);
        var token = await TokenAsync(student);
        using var first = await UploadAsync(student, url, token, "keep.txt");
        first.EnsureSuccessStatusCode();
        using var invalid = await UploadAsync(student, url, token, "next.exe");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("extension", await invalid.Content.ReadAsStringAsync());
        using var overLimit = await UploadAsync(student, url, token, "next.txt");
        Assert.Equal(HttpStatusCode.BadRequest, overLimit.StatusCode);
        Assert.Contains("File count exceeded", await overLimit.Content.ReadAsStringAsync());
        Assert.Equal("keep.txt", Assert.Single((await OwnAsync(student, url)).Files).OriginalFileName);
    }

    [Fact]
    public async Task ConcurrentUploadsUseOneDraftAndNeverExceedLimit()
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data, maxFiles: 1);
        using var first = await data.LoginAsync(data.Student);
        using var second = await data.LoginAsync(data.Student);
        var url = AssignmentUrl(data);
        var firstToken = await TokenAsync(first);
        var secondToken = await TokenAsync(second);
        var responses = await Task.WhenAll(
            UploadAsync(first, url, firstToken, "first.txt"), UploadAsync(second, url, secondToken, "second.txt"));
        using var response1 = responses[0];
        using var response2 = responses[1];
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.BadRequest);
        Assert.Single((await OwnAsync(first, url)).Files);

        await using var db = await api.OpenDbAsync();
        Assert.Single(await db.AssignmentSubmissions.IgnoreQueryFilters().Where(s => s.AssignmentId == assignment.Id).ToListAsync());
        Assert.Single(await db.FileAssets.Where(f => f.UserId == data.Student.Id).ToListAsync());
    }

    [Fact]
    public async Task ConcurrentUploadAndSubmitLeaveTheFinalAttachmentSetUnchanged()
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data);
        using var uploader = await data.LoginAsync(data.Student);
        using var submitter = await data.LoginAsync(data.Student);
        var url = AssignmentUrl(data);
        var uploadToken = await TokenAsync(uploader);
        var submitToken = await TokenAsync(submitter);
        var responses = await Task.WhenAll(
            UploadAsync(uploader, url, uploadToken), SubmitAsync(submitter, url, submitToken, "Original answer"));
        using var upload = responses[0];
        Assert.Contains(upload.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
        var saved = await ReadSuccessAsync(responses[1]);
        Assert.Equal(upload.IsSuccessStatusCode ? 1 : 0, saved.Files.Length);
        var repeat = await ReadSuccessAsync(await SubmitAsync(submitter, url, submitToken, "Replacement answer"));
        var restored = await OwnAsync(submitter, url);
        Assert.Equal("Original answer", restored.SubmissionText);
        Assert.Equal(restored.SubmittedOn, repeat.SubmittedOn);
        Assert.Equal(saved.Files.Select(f => f.Id), restored.Files.Select(f => f.Id));
        Assert.Equal(saved.Files.Select(f => f.Id), repeat.Files.Select(f => f.Id));
        await using var db = await api.OpenDbAsync();
        Assert.Single(await db.AssignmentSubmissions.IgnoreQueryFilters().Where(s => s.AssignmentId == assignment.Id).ToListAsync());
    }

    [Fact]
    public async Task StorageFailureDoesNotCreateAnEmptyDraft()
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data);
        using var student = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        var submissions = Path.Combine(api.StorageRoot, "submissions");
        var backup = submissions + "-storage-test";
        var hadDirectory = Directory.Exists(submissions);
        if (hadDirectory)
            Directory.Move(submissions, backup);
        try
        {
            await File.WriteAllTextAsync(submissions, "Path occupied by a file");
            using var response = await UploadAsync(student, AssignmentUrl(data), token);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            await AssertNoWritesAsync(data, assignment.Id);
        }
        finally
        {
            File.Delete(submissions);
            if (hadDirectory)
                Directory.Move(backup, submissions);
        }
    }

    [Fact]
    public async Task LinkWriteFailureRollsBackMetadataAndRemovesTheStagedFile()
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data);
        using var student = await data.LoginAsync(data.Student);
        var url = AssignmentUrl(data);
        var token = await TokenAsync(student);
        using var first = await UploadAsync(student, url, token, "keep.txt");
        first.EnsureSuccessStatusCode();
        var before = Directory.GetFiles(Path.Combine(api.StorageRoot, "submissions"), "*", SearchOption.AllDirectories).Order().ToArray();

        await using var db = await api.OpenDbAsync();
        // Force the second link insertion to fail after staging, without validating existing rows.
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE assignment_files ADD CONSTRAINT test_reject_second_attachment
            CHECK (order_index <> 1) NOT VALID
            """);
        try
        {
            using var failed = await UploadAsync(student, url, token, "failed.txt");
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal("keep.txt", Assert.Single((await OwnAsync(student, url)).Files).OriginalFileName);
            Assert.Single(await db.AssignmentSubmissions.Where(s => s.AssignmentId == assignment.Id).ToListAsync());
            Assert.Single(await db.FileAssets.IgnoreQueryFilters().Where(f => f.UserId == data.Student.Id).ToListAsync());
            Assert.Equal(before, Directory.GetFiles(Path.Combine(api.StorageRoot, "submissions"), "*", SearchOption.AllDirectories).Order().ToArray());
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE assignment_files DROP CONSTRAINT test_reject_second_attachment");
        }
    }

    [Fact]
    public async Task GenericRouteServesPrivateFilesOnlyToTheCurrentAssignmentOwner()
    {
        await using var data = new WorkspaceData(api);
        await SeedAsync(data);
        await using var db = await api.OpenDbAsync();
        db.Enrollments.Add(new Enrollment { CourseId = data.Course.Id, UserId = data.Unenrolled.Id });
        await db.SaveChangesAsync();
        using var owner = await data.LoginAsync(data.Student);
        using var peer = await data.LoginAsync(data.Unenrolled);
        using var anonymous = api.CreateClient();
        using var upload = await UploadAsync(owner, AssignmentUrl(data), await TokenAsync(owner), "my report.txt");
        upload.EnsureSuccessStatusCode();
        var file = (await upload.Content.ReadFromJsonAsync<AssignmentFileResponse>())!.FileInfo;
        var fileUrl = FileUrl(file.Id);
        using var privateResponse = await owner.GetAsync(fileUrl);
        privateResponse.EnsureSuccessStatusCode();
        Assert.Equal(Payload, await privateResponse.Content.ReadAsByteArrayAsync());
        Assert.Equal("text/plain", privateResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal("my report.txt", privateResponse.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.True(privateResponse.Headers.CacheControl?.NoStore);
        await AssertNotFoundAsync(anonymous, fileUrl);
        await AssertNotFoundAsync(peer, fileUrl);

        var enrollment = await db.Enrollments.SingleAsync(e => e.CourseId == data.Course.Id && e.UserId == data.Student.Id);
        enrollment.IsDeleted = true;
        await db.SaveChangesAsync();
        await AssertNotFoundAsync(owner, fileUrl);
        using var denied = await UploadAsync(owner, AssignmentUrl(data), await TokenAsync(owner));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [Theory]
    [InlineData("deleted link")]
    [InlineData("deleted submission")]
    [InlineData("different file owner")]
    [InlineData("unlinked asset")]
    public async Task DeadOrMismatchedAttachmentRelationshipsStayPrivate(string scenario)
    {
        await using var data = new WorkspaceData(api);
        await SeedAsync(data);
        using var student = await data.LoginAsync(data.Student);
        using var anonymous = api.CreateClient();
        using var upload = await UploadAsync(student, AssignmentUrl(data), await TokenAsync(student));
        upload.EnsureSuccessStatusCode();
        var file = (await upload.Content.ReadFromJsonAsync<AssignmentFileResponse>())!.FileInfo;
        await using var db = await api.OpenDbAsync();
        var link = await db.AssignmentFiles.Include(f => f.File).Include(f => f.Submission)
            .SingleAsync(f => f.Submission.UserId == data.Student.Id);
        var path = Path.Combine(api.StorageRoot, link.File.StoragePath);
        Assert.True(File.Exists(path));
        switch (scenario)
        {
            case "deleted link":
                // Classification must remember deleted links even for assets outside the submissions folder.
                link.File.StoragePath = "avatars/" + Path.GetFileName(path);
                var destination = Path.Combine(api.StorageRoot, link.File.StoragePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(path, destination);
                link.IsDeleted = true;
                break;
            case "deleted submission":
                link.Submission.IsDeleted = true;
                break;
            case "different file owner":
                link.File.UserId = data.Unenrolled.Id;
                break;
            case "unlinked asset":
                await db.AssignmentFiles.Where(f => f.Id == link.Id).ExecuteDeleteAsync();
                break;
        }
        await db.SaveChangesAsync();
        await AssertNotFoundAsync(anonymous, FileUrl(file.Id));
        await AssertNotFoundAsync(student, FileUrl(file.Id));
    }

    [Fact]
    public async Task SelfDeleteRemovesExistingAttachmentAccessAndPhysicalBytes()
    {
        await using var data = new WorkspaceData(api);
        await SeedAsync(data);
        using var student = await data.LoginAsync(data.Student);
        var url = AssignmentUrl(data);
        using var upload = await UploadAsync(student, url, await TokenAsync(student));
        upload.EnsureSuccessStatusCode();
        var file = (await upload.Content.ReadFromJsonAsync<AssignmentFileResponse>())!.FileInfo;
        await using var db = await api.OpenDbAsync();
        var asset = await db.FileAssets.SingleAsync(f => f.UserId == data.Student.Id);
        var path = Path.Combine(api.StorageRoot, asset.StoragePath);
        using var removed = await student.DeleteAsync(url + "/submit");
        removed.EnsureSuccessStatusCode();
        Assert.False(File.Exists(path));
        await AssertNotFoundAsync(student, FileUrl(file.Id));
        Assert.Empty((await OwnAsync(student, url)).Files);
    }

    [Theory]
    [InlineData("avatars")]
    [InlineData("course-backgrounds")]
    public async Task PublicImagesRemainAvailableWithoutAuthentication(string folder)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var filename = Guid.NewGuid().ToString("N") + ".png";
        var directory = Path.Combine(api.StorageRoot, folder);
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, filename), Payload);
        await using var db = await api.OpenDbAsync();
        var image = new FileAsset
        {
            UserId = data.Owner.Id, StoragePath = folder + "/" + filename,
            OriginalFileName = filename, ContentType = "image/png", SizeInBytes = Payload.Length
        };
        db.FileAssets.Add(image);
        await db.SaveChangesAsync();
        using var anonymous = api.CreateClient();
        using var response = await anonymous.GetAsync(FileUrl(api.Encode(image.Id)));
        response.EnsureSuccessStatusCode();
        Assert.Equal(Payload, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
    }

    private async Task<Assignment> SeedAsync(WorkspaceData data, SubmissionType type = SubmissionType.Both,
        string? reason = null, int maxFiles = 2)
    {
        await data.SeedAsync();
        await using var db = await api.OpenDbAsync();
        var assignment = new Assignment
        {
            ActivityId = data.SecondActivity.Id,
            SubmissionType = type,
            InstructionsMD = "Attach your work.",
            AllowedExtensions = [".txt"],
            MaxFileSizeKb = 1,
            MaxFileCount = maxFiles,
            MinTextLength = 4,
            MaxTextLength = 32,
            OpenDate = reason == "future" ? DateTime.UtcNow.AddDays(1) : null,
            CloseDate = reason == "closed" ? DateTime.UtcNow.AddDays(-1) : null
        };
        db.Assignments.Add(assignment);
        await db.SaveChangesAsync();
        return assignment;
    }

    private string AssignmentUrl(WorkspaceData data) => $"/api/assignment/{api.Encode(data.SecondActivity.Id)}";
    private static string FileUrl(string fileId) => $"/api/file/{fileId}";

    private static async Task<string> TokenAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/antiforgery/token")).GetProperty("token").GetString()!;

    private static async Task<SubmissionDetailResponse> OwnAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<SubmissionDetailResponse>(url + "/submission/student-self"))!;

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string url, string? token,
        string filename = "report.txt", byte[]? bytes = null)
    {
        using var multipart = new MultipartFormDataContent();
        var data = new ByteArrayContent(bytes ?? Payload);
        data.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        multipart.Add(data, "file", filename);
        return await PostAsync(client, url + "/upload", token, multipart);
    }

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, string url, string token, string? text) =>
        PostAsync(client, url + "/submit", token, JsonContent.Create(new SubmissionRequest(text)));

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string? token, HttpContent content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        if (token is not null)
            request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static async Task<SubmissionDetailResponse> ReadSuccessAsync(HttpResponseMessage response)
    {
        using (response)
        {
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<SubmissionDetailResponse>())!;
        }
    }

    private static async Task AssertNotFoundAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task AssertNoWritesAsync(WorkspaceData data, long assignmentId)
    {
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.AssignmentSubmissions.IgnoreQueryFilters().AnyAsync(s => s.AssignmentId == assignmentId));
        Assert.False(await db.FileAssets.IgnoreQueryFilters().AnyAsync(f => f.UserId == data.Student.Id));
    }
}
