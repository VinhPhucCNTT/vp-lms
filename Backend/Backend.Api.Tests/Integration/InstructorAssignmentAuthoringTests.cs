using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using static Backend.Api.Tests.Core.AssignmentManagementContractTests;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;
using static Backend.Api.Tests.Integration.InstructorModuleManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class InstructorAssignmentAuthoringTests(WorkspaceApiFactory api)
{
    [Fact]
    public async Task ManagementRequiresRoleOwnershipLiveParentsAndAntiforgery()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var admin = await data.LoginAsync(await data.AddAdminAsync());
        using var student = await data.LoginAsync(data.Student);
        using var anonymous = api.CreateClient();
        var csrf = await CsrfAsync(owner);
        var module = api.Encode(data.DraftModule.Id);
        var input = Request();
        var operation = input.CreationOperationId!.Value;
        var item = await ReadAsync<ManagedAssignmentResponse>(Create(owner, csrf, module, input));
        Assert.False(item.IsPublished);

        async Task Denied(HttpClient client, string? token, HttpStatusCode status, bool reads = true)
        {
            if (reads)
            {
                await ExpectAsync(client.GetAsync(Detail(item.Id)), status);
                await ExpectAsync(client.GetAsync(Recovery(module, operation)), status);
            }
            await ExpectAsync(Create(client, token, module, input), status);
            await ExpectAsync(Edit(client, token, item.Id, new AssignmentEditRequest("Denied", "")), status);
            await ExpectAsync(Publish(client, token, item.Id, true), status);
        }

        await Denied(anonymous, null, HttpStatusCode.Unauthorized);
        await Denied(student, await CsrfAsync(student), HttpStatusCode.Forbidden);
        await Denied(other, await CsrfAsync(other), HttpStatusCode.NotFound);
        await Denied(admin, await CsrfAsync(admin), HttpStatusCode.NotFound);
        await Denied(owner, null, HttpStatusCode.BadRequest, reads: false);
        await Denied(owner, "invalid", HttpStatusCode.BadRequest, reads: false);
        await ExpectAsync(Create(owner, csrf, api.Encode(data.DeletedModule.Id), input), HttpStatusCode.NotFound);
        Assert.Null((await Recover(owner, module, Guid.NewGuid())).Assignment);

        using (var detail = await owner.GetAsync(Detail(item.Id)))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            Assert.True(detail.Headers.CacheControl!.Private);
            Assert.True(detail.Headers.CacheControl.NoStore);
        }
        using (var recovery = await owner.GetAsync(Recovery(module, operation)))
        {
            Assert.Equal(HttpStatusCode.OK, recovery.StatusCode);
            Assert.True(recovery.Headers.CacheControl!.Private);
            Assert.True(recovery.Headers.CacheControl.NoStore);
        }

        await using var db = await api.OpenDbAsync();
        var ownedModule = db.CourseModules.Where(m => m.Id == data.DraftModule.Id);
        await ownedModule.ExecuteUpdateAsync(s => s.SetProperty(m => m.IsDeleted, true));
        await Denied(owner, csrf, HttpStatusCode.NotFound);
        await ownedModule.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(m => m.IsDeleted, false));
        await db.Courses.Where(c => c.Id == data.Course.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true));
        await Denied(owner, csrf, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task MixedConcurrentAppendsAndReplaysPreserveOrderAndCurrentSavedState()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var input = Request();
        var operation = input.CreationOperationId!.Value;
        var distinct = input with { CreationOperationId = Guid.NewGuid() };
        var lessonRequest = new LessonCreateRequest(input.Title, "Lesson", Guid.NewGuid());

        var first = ReadAsync<ManagedAssignmentResponse>(Create(owner, token, module, input));
        var retry = ReadAsync<ManagedAssignmentResponse>(Create(owner, token, module, input));
        var second = ReadAsync<ManagedAssignmentResponse>(Create(owner, token, module, distinct));
        var lesson = ReadAsync<ManagedLessonResponse>(JsonAsync(owner, HttpMethod.Post, $"/api/lesson/{module}", token, lessonRequest));
        await Task.WhenAll(first, retry, second, lesson);
        var saved = await first;
        Assert.Equivalent(saved, await retry);
        Assert.Equal(new[] { 21, 22, 23 }, new[] { saved.OrderIndex, (await second).OrderIndex, (await lesson).OrderIndex }.Order());
        Assert.NotEqual(saved.Id, (await second).Id);
        Assert.Equal(saved.Title, (await second).Title);

        var otherModule = api.Encode(data.EmptyModule.Id);
        var independent = await ReadAsync<ManagedAssignmentResponse>(Create(owner, token, otherModule, input));
        Assert.NotEqual(saved.Id, independent.Id);
        Assert.Equal(0, independent.OrderIndex);
        var edited = await ReadAsync<ManagedAssignmentResponse>(Edit(owner, token, saved.Id,
            new AssignmentEditRequest(" Corrected title ", "# Updated\n  ")));
        Assert.Equivalent(saved with { Title = "Corrected title", ContentMarkdown = "# Updated\n  " }, edited);
        var published = await ReadAsync<ManagedAssignmentResponse>(Publish(owner, token, saved.Id, true));
        Assert.Equivalent(edited with { IsPublished = true }, published);
        Assert.Equivalent(published, await ReadAsync<ManagedAssignmentResponse>(Publish(owner, token, saved.Id, true)));
        Assert.Equivalent(published, (await Recover(owner, module, operation)).Assignment);

        var equivalent = input with { AllowedExtensions = [".PDF", ".txt", ".TXT"], OpenDate = "2020-01-01T00:00:00Z" };
        Assert.Equivalent(published, await ReadAsync<ManagedAssignmentResponse>(Create(owner, token, module, equivalent)));
        await ExpectAsync(Create(owner, token, module, input with { MaxFileCount = 2 }), HttpStatusCode.Conflict);
        await ExpectAsync(Create(owner, token, module, input with { CreationOperationId = lessonRequest.CreationOperationId }),
            HttpStatusCode.Conflict);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, $"/api/lesson/{module}", token, lessonRequest with
        {
            CreationOperationId = operation
        }), HttpStatusCode.Conflict);
        await ExpectAsync(owner.GetAsync(Recovery(module, lessonRequest.CreationOperationId!.Value)), HttpStatusCode.Conflict);
        await ExpectAsync(Edit(owner, token, saved.Id, new { title = "Denied", contentMarkdown = "", maxFileCount = 90 }), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, Detail(saved.Id) + "/set-publish", token, new { }), HttpStatusCode.BadRequest);
        Assert.Equivalent(published, await ReadAsync<ManagedAssignmentResponse>(owner.GetAsync(Detail(saved.Id))));
        Assert.False((await ReadAsync<ManagedAssignmentResponse>(owner.GetAsync(Detail((await second).Id)))).IsPublished);

        await using var db = await api.OpenDbAsync();
        var row = await db.CourseActivities.Include(a => a.Assignment)
            .SingleAsync(a => a.ModuleId == data.MainModule.Id && a.CreationOperationId == operation);
        Assert.NotNull(row.CreationFingerprint);
        Assert.NotNull(row.Assignment);
        Assert.Equal(2, await db.Assignments.CountAsync(a => a.Activity.ModuleId == data.MainModule.Id));
        await db.CourseActivities.Where(a => a.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));
        await ExpectAsync(owner.GetAsync(Recovery(module, operation)), HttpStatusCode.Conflict);
        await ExpectAsync(Create(owner, token, module, input), HttpStatusCode.Conflict);
        await ExpectAsync(owner.GetAsync(Detail(saved.Id)), HttpStatusCode.NotFound);
        Assert.Equal(1, await db.CourseActivities.IgnoreQueryFilters()
            .CountAsync(a => a.ModuleId == data.MainModule.Id && a.CreationOperationId == operation));
    }

    [Fact]
    public async Task TypedSubtypeEligibilityAlsoControlsTheManagementCount()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var input = Request();
        var created = await ReadAsync<ManagedAssignmentResponse>(Create(owner, token, module, input));
        await using var db = await api.OpenDbAsync();
        var malformed = new CourseActivity
        {
            ModuleId = data.MainModule.Id, Title = "Mixed", Type = ActivityType.Assignment, OrderIndex = 50,
            Assignment = new Assignment { SubmissionType = SubmissionType.Text, InstructionsMD = "" },
            Lesson = new Lesson { ContentMarkdown = "" }
        };
        db.Add(malformed);
        await db.SaveChangesAsync();
        var row = await db.Assignments.SingleAsync(a => a.Activity.CreationOperationId == input.CreationOperationId);
        await db.Assignments.Where(a => a.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));

        foreach (var id in new[] { created.Id, api.Encode(malformed.Id), api.Encode(data.SecondActivity.Id),
            api.Encode(data.FirstActivity.Id) })
        {
            await ExpectAsync(owner.GetAsync(Detail(id)), HttpStatusCode.NotFound);
            await ExpectAsync(Edit(owner, token, id, new AssignmentEditRequest("Denied", "")), HttpStatusCode.NotFound);
            await ExpectAsync(Publish(owner, token, id, true), HttpStatusCode.NotFound);
        }
        await ExpectAsync(owner.GetAsync(Recovery(module, input.CreationOperationId!.Value)), HttpStatusCode.Conflict);
        await ExpectAsync(Create(owner, token, module, input), HttpStatusCode.Conflict);
        var list = await ReadAsync<PaginatedResponse<InstructorActivityResponse>>(
            owner.GetAsync($"/api/module/instructor/{module}/activities"));
        var modules = await ReadAsync<PaginatedResponse<ManagedModuleResponse>>(
            owner.GetAsync($"/api/course/instructor/{api.Encode(data.Course.Id)}/modules"));
        Assert.DoesNotContain(list.Data, a => a.Type == ActivityType.Assignment);
        Assert.Equal(2, list.MaxCount);
        Assert.Equal(list.MaxCount, Assert.Single(modules.Data, m => m.Id == module).ActivityCount);
    }

    [Fact]
    public async Task SubtypeFailureRollsBackCreationAndMetadata()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var original = await ReadAsync<ManagedAssignmentResponse>(Create(owner, token, module, Request()));
        var invalid = Request() with { ContentMarkdown = "assignment-it-forced-subtype-failure" };
        await using var db = await api.OpenDbAsync();
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE assignments ADD CONSTRAINT assignment_it_forced_failure
            CHECK (instructions_md <> 'assignment-it-forced-subtype-failure') NOT VALID
            """);
        try
        {
            await ExpectAsync(Create(owner, token, module, invalid), HttpStatusCode.InternalServerError);
            Assert.Null((await Recover(owner, module, invalid.CreationOperationId!.Value)).Assignment);
            Assert.False(await db.CourseActivities.IgnoreQueryFilters().AnyAsync(a => a.CreationOperationId == invalid.CreationOperationId));
            await ExpectAsync(Edit(owner, token, original.Id, new AssignmentEditRequest("Must roll back", invalid.ContentMarkdown)),
                HttpStatusCode.InternalServerError);
            Assert.Equivalent(original, await ReadAsync<ManagedAssignmentResponse>(owner.GetAsync(Detail(original.Id))));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE assignments DROP CONSTRAINT assignment_it_forced_failure");
        }

        var retry = await ReadAsync<ManagedAssignmentResponse>(Create(owner, token, module, invalid));
        Assert.Equal(original.OrderIndex + 1, retry.OrderIndex);
    }

    [Theory]
    [InlineData("Text", false, "Answer")]
    [InlineData("File", true, null)]
    [InlineData("Both", false, "Answer")]
    [InlineData("Both", true, null)]
    [InlineData("Both", true, "Answer")]
    public async Task NewlyAuthoredAssignmentsWorkThroughParticipationAndGrading(string mode, bool attach, string? answer)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var other = await data.LoginAsync(data.OtherInstructor);
        var ownerToken = await CsrfAsync(owner);
        var studentToken = await CsrfAsync(student);
        var module = api.Encode(data.MainModule.Id);
        var created = await ReadAsync<ManagedAssignmentResponse>(Create(owner, ownerToken, module, Request(mode)));
        var url = $"/api/assignment/{created.Id}";
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.NotFound);
        await ReadAsync<ManagedAssignmentResponse>(Publish(owner, ownerToken, created.Id, true));
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.OK);

        string? fileId = null;
        if (attach)
        {
            await ExpectAsync(Upload(student, studentToken, url, "work.exe", [1]), HttpStatusCode.BadRequest);
            await ExpectAsync(Upload(student, studentToken, url, "work.txt", new byte[2048]), HttpStatusCode.BadRequest);
            var attached = await ReadAsync<AssignmentFileResponse>(Upload(student, studentToken, url, "Work.TXT", [1, 2, 3]));
            fileId = attached.FileInfo.Id;
            await using var db = await api.OpenDbAsync();
            var file = await db.FileAssets.SingleAsync(f => f.UserId == data.Student.Id && f.OriginalFileName == "Work.TXT");
            data.TrackFile(file.Id);
            Assert.Equal(created.Id, attached.ActivityId);
            Assert.Equal(fileId, Assert.Single((await Own(student, url)).Files).Id);
            await ExpectAsync(Upload(student, studentToken, url, "extra.txt", [1]), HttpStatusCode.BadRequest);
            await ExpectAsync(other.GetAsync($"/api/file/{fileId}"), HttpStatusCode.NotFound);
            await ReadAsync<ManagedAssignmentResponse>(Publish(owner, ownerToken, created.Id, false));
            await ExpectAsync(student.GetAsync($"/api/file/{fileId}"), HttpStatusCode.NotFound);
            await ReadAsync<ManagedAssignmentResponse>(Publish(owner, ownerToken, created.Id, true));
            Assert.Equal(fileId, Assert.Single((await Own(student, url)).Files).Id);
        }
        if (answer is not null)
            await ExpectAsync(Submit(student, studentToken, url, " x "), HttpStatusCode.BadRequest);
        var finalized = await ReadAsync<SubmissionDetailResponse>(Submit(student, studentToken, url, answer));
        Assert.Equal("submitted", finalized.Status);
        Assert.Equal(answer, finalized.SubmissionText);
        Assert.Equal(attach ? 1 : 0, finalized.Files.Length);

        var list = await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(
            owner.GetAsync("/api/assignment-submission/instructor"));
        var summary = Assert.Single(list.Data, s => s.ActivityId == created.Id);
        var reviewUrl = $"/api/assignment-submission/{summary.SubmissionId}";
        await ExpectAsync(other.GetAsync(reviewUrl), HttpStatusCode.NotFound);
        await ReadAsync<ManagedAssignmentResponse>(Publish(owner, ownerToken, created.Id, false));
        var review = await ReadAsync<InstructorSubmissionDetail>(owner.GetAsync(reviewUrl));
        Assert.Equal(answer, review.SubmissionText);
        if (fileId is not null)
        {
            var download = $"{reviewUrl}/files/{fileId}";
            Assert.Equal(new byte[] { 1, 2, 3 }, await owner.GetByteArrayAsync(download));
            await ExpectAsync(other.GetAsync(download), HttpStatusCode.NotFound);
        }
        await ReadAsync<AssignmentGradeResponse>(JsonAsync(owner, HttpMethod.Post, reviewUrl + "/grade", ownerToken,
            new { score = 87.25m, feedbackText = "Read the notes." }));
        await ExpectAsync(student.GetAsync(url + "/submission/student-self"), HttpStatusCode.NotFound);
        await ReadAsync<ManagedAssignmentResponse>(Publish(owner, ownerToken, created.Id, true));
        var graded = await Own(student, url);
        Assert.Equal("graded", graded.Status);
        Assert.Equal(87.25m, graded.Score);
        Assert.Equal("Read the notes.", graded.FeedbackText);
        if (fileId is not null)
            Assert.Equal(new byte[] { 1, 2, 3 }, await student.GetByteArrayAsync($"/api/file/{fileId}"));
    }

    [Theory]
    [InlineData("2096-01-01T00:00:00Z", "2099-01-01T00:00:00Z")]
    [InlineData("2020-01-01T00:00:00Z", "2021-01-01T00:00:00Z")]
    public async Task AuthoredAvailabilityBlocksBothStudentWritePaths(string open, string close)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await CsrfAsync(owner);
        var studentToken = await CsrfAsync(student);
        var module = api.Encode(data.MainModule.Id);
        var input = Request() with { OpenDate = open, CloseDate = close };
        await ExpectAsync(Create(owner, token, module, input with { CloseDate = open }), HttpStatusCode.BadRequest);
        await ExpectAsync(Create(owner, token, module, input with { MaxFileSizeKb = 30_000 }), HttpStatusCode.BadRequest);
        Assert.Null((await Recover(owner, module, input.CreationOperationId!.Value)).Assignment);
        var saved = await ReadAsync<ManagedAssignmentResponse>(Create(owner, token, module, input));
        await ReadAsync<ManagedAssignmentResponse>(Publish(owner, token, saved.Id, true));
        var url = $"/api/assignment/{saved.Id}";
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.OK);
        await ExpectAsync(Upload(student, studentToken, url, "work.txt", [1]), HttpStatusCode.BadRequest);
        await ExpectAsync(Submit(student, studentToken, url, "Answer"), HttpStatusCode.BadRequest);
        var own = await Own(student, url);
        Assert.Null(own.SubmittedOn);
        Assert.Empty(own.Files);
    }

    private static string Detail(string id) => $"/api/assignment/instructor/{id}";
    private static string Recovery(string module, Guid operation) => $"/api/module/instructor/{module}/assignment-creations/{operation}";
    private static Task<AssignmentCreationRecoveryResponse> Recover(HttpClient client, string module, Guid operation) =>
        ReadAsync<AssignmentCreationRecoveryResponse>(client.GetAsync(Recovery(module, operation)));
    private static Task<HttpResponseMessage> Create(HttpClient client, string? token, string module, AssignmentCreateRequest input) =>
        JsonAsync(client, HttpMethod.Post, $"/api/module/instructor/{module}/assignments", token, input);
    private static Task<HttpResponseMessage> Edit(HttpClient client, string? token, string id, object input) =>
        JsonAsync(client, HttpMethod.Put, Detail(id), token, input);
    private static Task<HttpResponseMessage> Publish(HttpClient client, string? token, string id, bool published) =>
        JsonAsync(client, HttpMethod.Post, Detail(id) + "/set-publish", token, new AssignmentPublicationRequest(published));
    private static Task<HttpResponseMessage> Submit(HttpClient client, string token, string url, string? text) =>
        JsonAsync(client, HttpMethod.Post, url + "/submit", token, new SubmissionRequest(text));
    private static Task<SubmissionDetailResponse> Own(HttpClient client, string url) =>
        ReadAsync<SubmissionDetailResponse>(client.GetAsync(url + "/submission/student-self"));

    private static async Task<HttpResponseMessage> Upload(HttpClient client, string token, string url, string filename, byte[] bytes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url + "/upload");
        request.Headers.Add("X-CSRF-TOKEN", token);
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "file", filename);
        request.Content = form;
        return await client.SendAsync(request);
    }
}
