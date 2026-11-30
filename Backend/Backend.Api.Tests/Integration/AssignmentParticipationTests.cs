using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assignments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Users;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class AssignmentParticipationTests(WorkspaceApiFactory api)
{
    private const string AssignmentListUrl = "/api/assignment/";

    [Theory]
    [InlineData(SubmissionType.Text)]
    [InlineData(SubmissionType.Both)]
    public async Task ListedActivityIdSupportsTextParticipationWhenEnrollmentIsClosed(SubmissionType type)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data, type: type);
        Assert.False(data.Course.EnrollmentOpen);
        Assert.NotEqual(assignment.Id, assignment.ActivityId);
        using var student = await data.LoginAsync(data.Student);

        var activities = (await student.GetFromJsonAsync<PaginatedResponse<ActivityResponse>>(
            data.ActivitiesUrl(data.MainModule)))!;
        var activity = Assert.Single(activities.Data, a => a.Type == ActivityType.Assignment);
        var url = AssignmentListUrl + activity.Id;
        var list = (await student.GetFromJsonAsync<StudentAssignmentSummaryResponse[]>(AssignmentListUrl))!;
        var summary = Assert.Single(list);
        Assert.Equal(activity.Id, summary.Assignment.ActivityInfo.Id);
        Assert.Equal("pending", summary.Status);
        var detail = (await student.GetFromJsonAsync<AssignmentResponse>(url))!;
        Assert.Equal(activity.Id, detail.ActivityInfo.Id);
        Assert.Equal(assignment.InstructionsMD, detail.Info.InstructionsMD);
        Assert.Equal(type, detail.Info.SubmissionType);
        await AssertGetStatusAsync(student, AssignmentListUrl + api.Encode(assignment.Id), HttpStatusCode.NotFound);

        var empty = (await student.GetFromJsonAsync<SubmissionDetailResponse>(OwnUrl(url)))!;
        Assert.Equal(api.Encode(assignment.Id), empty.AssignmentId);
        Assert.Equal(api.Encode(data.Student.Id), empty.UserId);
        Assert.Equal("not-submitted", empty.Status);
        Assert.Null(empty.SubmittedOn);
        Assert.Empty(empty.Files);
        await AssertNoSubmissionAsync(assignment.Id);

        var token = await GetAntiforgeryTokenAsync(student);
        using var response = await SubmitAsync(student, url, "  My answer  ", token);
        response.EnsureSuccessStatusCode();
        var submitted = (await response.Content.ReadFromJsonAsync<SubmissionDetailResponse>())!;
        Assert.Equal("submitted", submitted.Status);
        Assert.Equal("My answer", submitted.SubmissionText);
        Assert.NotNull(submitted.SubmittedOn);

        using var repeated = await SubmitAsync(student, url, "Replacement answer", token);
        repeated.EnsureSuccessStatusCode();
        var unchanged = (await repeated.Content.ReadFromJsonAsync<SubmissionDetailResponse>())!;
        Assert.Equal(submitted.SubmissionText, unchanged.SubmissionText);
        Assert.NotNull(unchanged.SubmittedOn);
        Assert.InRange((submitted.SubmittedOn.Value - unchanged.SubmittedOn.Value).Duration().Ticks, 0, 9);

        using var freshSession = await data.LoginAsync(data.Student);
        var restored = (await freshSession.GetFromJsonAsync<SubmissionDetailResponse>(OwnUrl(url)))!;
        Assert.Equal(submitted.SubmissionText, restored.SubmissionText);
        Assert.Equal(unchanged.SubmittedOn, restored.SubmittedOn);
        Assert.Equal("submitted", restored.Status);
        await using var db = await api.OpenDbAsync();
        var saved = await db.AssignmentSubmissions.IgnoreQueryFilters().SingleAsync(s => s.AssignmentId == assignment.Id);
        Assert.Equal(data.Student.Id, saved.UserId);
        Assert.Equal(submitted.SubmissionText, saved.SubmissionText);
        Assert.Equal(restored.SubmittedOn, saved.SubmittedOn);
    }

    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("instructor", HttpStatusCode.Forbidden)]
    [InlineData("unenrolled", HttpStatusCode.NotFound)]
    [InlineData("admin", HttpStatusCode.NotFound)]
    public async Task DirectAssignmentRoutesRequireStudentPolicyAndEnrollment(string caller, HttpStatusCode denied)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data);
        if (caller == "admin")
        {
            await using var db = await api.OpenDbAsync();
            await db.Users.Where(u => u.Id == data.OtherInstructor.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.Role, UserRoles.Admin));
        }
        using var client = caller switch
        {
            "anonymous" => api.CreateClient(),
            "instructor" => await data.LoginAsync(data.Owner),
            "admin" => await data.LoginAsync(data.OtherInstructor),
            _ => await data.LoginAsync(data.Unenrolled)
        };
        var url = Url(data);
        if (denied == HttpStatusCode.NotFound)
            await AssertListEmptyAsync(client);
        else
            await AssertGetStatusAsync(client, AssignmentListUrl, denied);
        await AssertGetStatusAsync(client, url, denied);
        await AssertGetStatusAsync(client, OwnUrl(url), denied);
        var token = caller == "anonymous" ? null : await GetAntiforgeryTokenAsync(client);
        using var submit = await SubmitAsync(client, url, "My answer", token);
        Assert.Equal(denied, submit.StatusCode);
        await AssertNoSubmissionAsync(assignment.Id);
    }

    [Theory]
    [InlineData("removed enrollment")]
    [InlineData("draft course")]
    [InlineData("deleted course")]
    [InlineData("draft module")]
    [InlineData("deleted module")]
    [InlineData("draft activity")]
    [InlineData("deleted activity")]
    [InlineData("deleted assignment")]
    [InlineData("wrong activity type")]
    public async Task InaccessibleAssignmentsAreHiddenAndMutationsLeaveExistingDraftIntact(string reason)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data, type: SubmissionType.Both);
        using var student = await data.LoginAsync(data.Student);
        await using (var db = await api.OpenDbAsync())
        {
            db.AssignmentSubmissions.Add(new AssignmentSubmission
            {
                AssignmentId = assignment.Id,
                UserId = data.Student.Id,
                SubmissionText = "Existing draft"
            });
            switch (reason)
            {
                case "removed enrollment":
                    db.Enrollments.Remove(await db.Enrollments.SingleAsync(e => e.CourseId == data.Course.Id));
                    break;
                case "draft course":
                case "deleted course":
                    var course = await db.Courses.SingleAsync(c => c.Id == data.Course.Id);
                    course.IsDeleted = reason == "deleted course";
                    course.IsPublished = course.IsDeleted;
                    break;
                case "draft module":
                case "deleted module":
                    var module = await db.CourseModules.SingleAsync(m => m.Id == data.MainModule.Id);
                    module.IsDeleted = reason == "deleted module";
                    module.IsPublished = module.IsDeleted;
                    break;
                case "draft activity":
                case "deleted activity":
                case "wrong activity type":
                    var activity = await db.CourseActivities.SingleAsync(a => a.Id == assignment.ActivityId);
                    activity.IsDeleted = reason == "deleted activity";
                    activity.IsPublished = reason != "draft activity";
                    if (reason == "wrong activity type")
                        activity.Type = ActivityType.Lesson;
                    break;
                case "deleted assignment":
                    var content = await db.Assignments.SingleAsync(a => a.Id == assignment.Id);
                    content.IsDeleted = true;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(reason));
            }
            await db.SaveChangesAsync();
        }

        await AssertUnavailableAsync(student, Url(data));

        await using var verification = await api.OpenDbAsync();
        var draft = await verification.AssignmentSubmissions.IgnoreQueryFilters()
            .SingleAsync(s => s.AssignmentId == assignment.Id);
        Assert.False(draft.IsDeleted);
        Assert.Equal("Existing draft", draft.SubmissionText);
        Assert.Null(draft.SubmittedOn);
        Assert.False(await verification.AssignmentFiles.IgnoreQueryFilters().AnyAsync(f => f.SubmissionId == draft.Id));
        Assert.False(await verification.FileAssets.IgnoreQueryFilters().AnyAsync(f => f.UserId == data.Student.Id));
    }

    [Fact]
    public async Task MissingAssignmentSubtypeIsHandledGracefully()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var student = await data.LoginAsync(data.Student);
        await AssertUnavailableAsync(student, Url(data));
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.AssignmentSubmissions.IgnoreQueryFilters().AnyAsync(s => s.UserId == data.Student.Id));
        Assert.False(await db.FileAssets.IgnoreQueryFilters().AnyAsync(f => f.UserId == data.Student.Id));
    }

    [Fact]
    public async Task AnEnrolledStudentCanReadAndRemoveOnlyTheirOwnSubmission()
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data, enrollSecondStudent: true);
        using var first = await data.LoginAsync(data.Student);
        using var second = await data.LoginAsync(data.Unenrolled);
        var url = Url(data);
        using var firstSubmit = await SubmitAsync(first, url, "First student's work", await GetAntiforgeryTokenAsync(first));
        firstSubmit.EnsureSuccessStatusCode();
        var otherView = (await second.GetFromJsonAsync<SubmissionDetailResponse>(OwnUrl(url)))!;
        Assert.Equal(api.Encode(data.Unenrolled.Id), otherView.UserId);
        Assert.Null(otherView.SubmissionText);
        Assert.Null(otherView.SubmittedOn);
        Assert.Empty(otherView.Files);
        var list = (await second.GetFromJsonAsync<StudentAssignmentSummaryResponse[]>(AssignmentListUrl))!;
        Assert.Equal("pending", Assert.Single(list).Status);
        using var denied = await second.DeleteAsync(url + "/submit");
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);

        using var secondSubmit = await SubmitAsync(second, url, "Second student's work", await GetAntiforgeryTokenAsync(second));
        secondSubmit.EnsureSuccessStatusCode();
        using var removed = await second.DeleteAsync(url + "/submit");
        removed.EnsureSuccessStatusCode();
        var firstView = (await first.GetFromJsonAsync<SubmissionDetailResponse>(OwnUrl(url)))!;
        Assert.Equal("First student's work", firstView.SubmissionText);
        await using var db = await api.OpenDbAsync();
        var active = await db.AssignmentSubmissions.SingleAsync(s => s.AssignmentId == assignment.Id);
        Assert.Equal(data.Student.Id, active.UserId);
    }

    [Theory]
    [InlineData("blank", SubmissionType.Text, "  ", "A text response is required.")]
    [InlineData("short", SubmissionType.Text, " a ", "at least 3 characters")]
    [InlineData("long", SubmissionType.Text, "  abcdefghi  ", "at most 8 characters")]
    [InlineData("file-only", SubmissionType.File, "abc", "accepts files only")]
    [InlineData("upcoming", SubmissionType.Text, "abc", "not available yet")]
    [InlineData("closed", SubmissionType.Text, "abc", "closed for submissions")]
    public async Task InvalidTextSubmissionsDoNotCreateRecords(string scenario, SubmissionType type, string text, string error)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data, type, scenario);
        using var student = await data.LoginAsync(data.Student);
        using var response = await SubmitAsync(student, Url(data), text, await GetAntiforgeryTokenAsync(student));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(error, await response.Content.ReadAsStringAsync());
        await AssertNoSubmissionAsync(assignment.Id);
    }

    [Theory]
    [InlineData(false, "missing")]
    [InlineData(true, "missing")]
    [InlineData(true, "invalid")]
    [InlineData(true, "mismatched")]
    [InlineData(false, "valid")]
    public async Task JsonSubmitRequiresAValidAntiforgeryCookieAndHeader(bool keepCookie, string header)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAsync(data);
        using var student = await data.LoginAsync(data.Student);
        using var withoutCookie = api.CreateClient();
        withoutCookie.DefaultRequestHeaders.Authorization = student.DefaultRequestHeaders.Authorization;
        var token = await GetAntiforgeryTokenAsync(student);
        var headerValue = header switch
        {
            "valid" => token,
            "invalid" => "invalid-token",
            "mismatched" => await GetAntiforgeryTokenAsync(withoutCookie),
            _ => null
        };

        using var response = await SubmitAsync(keepCookie ? student : withoutCookie, Url(data), "My answer", headerValue);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Antiforgery validation failed.", await response.Content.ReadAsStringAsync());
        await AssertNoSubmissionAsync(assignment.Id);
    }

    private async Task<Assignment> SeedAsync(WorkspaceData data, SubmissionType type = SubmissionType.Text,
        string? scenario = null, bool enrollSecondStudent = false)
    {
        await data.SeedAsync();
        await using var db = await api.OpenDbAsync();
        var assignment = new Assignment
        {
            Id = (long)int.MaxValue + data.SecondActivity.Id,
            ActivityId = data.SecondActivity.Id,
            InstructionsMD = "## Instructions\nWrite an answer.",
            SubmissionType = type,
            AllowedExtensions = [".txt"],
            MinTextLength = type == SubmissionType.Text ? 3 : null,
            MaxTextLength = scenario == "long" ? 8 : null,
            OpenDate = scenario == "upcoming" ? DateTime.UtcNow.AddDays(1) : null,
            CloseDate = scenario == "closed" ? DateTime.UtcNow.AddDays(-1) : null
        };
        db.Assignments.Add(assignment);
        if (enrollSecondStudent)
            db.Enrollments.Add(new Enrollment { CourseId = data.Course.Id, UserId = data.Unenrolled.Id });
        await db.SaveChangesAsync();
        return assignment;
    }

    private string Url(WorkspaceData data) => AssignmentListUrl + api.Encode(data.SecondActivity.Id);

    private static string OwnUrl(string url) => url + "/submission/student-self";

    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client)
    {
        var payload = await client.GetFromJsonAsync<JsonElement>("/api/antiforgery/token");
        return payload.GetProperty("token").GetString()!;
    }

    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string url, string text, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url + "/submit")
        {
            Content = JsonContent.Create(new SubmissionRequest(text))
        };
        if (token is not null)
            request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static async Task AssertUnavailableAsync(HttpClient student, string url)
    {
        await AssertListEmptyAsync(student);
        await AssertGetStatusAsync(student, url, HttpStatusCode.NotFound);
        await AssertGetStatusAsync(student, OwnUrl(url), HttpStatusCode.NotFound);
        var token = await GetAntiforgeryTokenAsync(student);
        using var submit = await SubmitAsync(student, url, "My answer", token);
        Assert.Equal(HttpStatusCode.NotFound, submit.StatusCode);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("example"), "file", "work.txt");
        using var request = new HttpRequestMessage(HttpMethod.Post, url + "/upload") { Content = form };
        request.Headers.Add("X-CSRF-TOKEN", token);
        using var upload = await student.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, upload.StatusCode);
        using var delete = await student.DeleteAsync(url + "/submit");
        Assert.Equal(HttpStatusCode.BadRequest, delete.StatusCode);
    }

    private static async Task AssertListEmptyAsync(HttpClient client)
    {
        var list = await client.GetFromJsonAsync<StudentAssignmentSummaryResponse[]>(AssignmentListUrl);
        Assert.NotNull(list);
        Assert.Empty(list);
    }

    private static async Task AssertGetStatusAsync(HttpClient client, string url, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(expected, response.StatusCode);
    }

    private async Task AssertNoSubmissionAsync(long assignmentId)
    {
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.AssignmentSubmissions.IgnoreQueryFilters().AnyAsync(s => s.AssignmentId == assignmentId));
    }
}
