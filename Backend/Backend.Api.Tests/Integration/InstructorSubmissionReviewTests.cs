using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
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
public sealed class InstructorSubmissionReviewTests(WorkspaceApiFactory api)
{
    private const string Root = "/api/assignment-submission";
    private const string Pending = Root + "/pending/instructor";
    private const string List = Root + "/instructor";

    [Fact]
    public async Task OwnerCanPageAndFilterFinalizedRowsWithCorrectIdsAndReviewAnExistingGrade()
    {
        await using var fixture = new WorkspaceData(api);
        await fixture.SeedAsync();
        await using var db = await api.OpenDbAsync();
        var assignment = CreateAssignment(fixture.SecondActivity.Id);
        var draftAssignment = CreateAssignment(fixture.FirstActivity.Id);
        var submittedOn = new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var graded = new AssignmentSubmission
        {
            Assignment = assignment, UserId = fixture.Student.Id, SubmittedOn = submittedOn, SubmissionText = "Graded text",
            Grade = new AssignmentGrade { GraderId = fixture.Owner.Id, Score = 0, FeedbackText = "Read this feedback." }
        };
        var pending = new AssignmentSubmission
        {
            Assignment = assignment, UserId = fixture.Unenrolled.Id, SubmittedOn = submittedOn, SubmissionText = "<b>Plain text</b>"
        };
        var wrongType = new AssignmentSubmission
        {
            Assignment = draftAssignment, UserId = fixture.Unenrolled.Id, SubmittedOn = submittedOn
        };
        db.AddRange(graded, pending, wrongType,
            new AssignmentSubmission { Assignment = draftAssignment, UserId = fixture.Student.Id });
        await db.SaveChangesAsync();

        using var owner = await fixture.LoginAsync(fixture.Owner);
        var ids = new[] { graded.Id, pending.Id }.OrderDescending().Select(api.Encode).ToArray();
        Assert.Contains(new[] { graded.Id, pending.Id }, id => id != assignment.Id);
        var first = await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(owner, List + "?pageSize=1");
        Assert.Equal(1, first.PageNumber);
        Assert.Equal(1, first.PageSize);
        Assert.Equal(2, first.MaxCount);
        Assert.Equal(ids[0], Assert.Single(first.Data).SubmissionId);
        var second = await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(owner, List + "?pageSize=1&pageNumber=2");
        Assert.Equal(2, second.MaxCount);
        Assert.Equal(ids[1], Assert.Single(second.Data).SubmissionId);
        var third = await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(owner, List + "?pageSize=1&pageNumber=3");
        Assert.Equal(2, third.MaxCount);
        Assert.Empty(third.Data);

        var row = Assert.Single((await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(owner, List + "?status=submitted")).Data);
        Assert.Equal(api.Encode(pending.Id), row.SubmissionId);
        Assert.Equal(api.Encode(assignment.Id), row.AssignmentId);
        Assert.Equal(api.Encode(fixture.SecondActivity.Id), row.ActivityId);
        Assert.Equal(api.Encode(fixture.MainModule.Id), row.ModuleId);
        Assert.Equal(api.Encode(fixture.Course.Id), row.CourseId);
        Assert.Equal(api.Encode(fixture.Unenrolled.Id), row.StudentId);
        Assert.Equal("Unenrolled Integration", row.StudentName);
        Assert.Equal(fixture.Course.Title, row.CourseTitle);
        Assert.Equal(fixture.SecondActivity.Title, row.AssignmentTitle);
        Assert.Equal(submittedOn, row.SubmittedOn);
        Assert.Equal("submitted", row.Status);
        Assert.Equal(row, Assert.Single(await ReadAsync<InstructorSubmissionSummary[]>(owner, Pending + "?count=1")));
        var stats = await ReadAsync<InstructorStatsResponse>(owner, "/api/dashboard/instructor");
        Assert.Equal(1, stats.PendingAssignments);
        Assert.Equal(1, stats.PendingSubmissions);

        var gradedPage = await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(owner, List + "?status=graded");
        Assert.Equal(1, gradedPage.MaxCount);
        Assert.Equal(api.Encode(graded.Id), Assert.Single(gradedPage.Data).SubmissionId);
        var detail = await ReadAsync<InstructorSubmissionDetail>(owner, DetailUrl(graded));
        Assert.Equal("graded", detail.Submission.Status);
        Assert.Equal(0m, detail.Score);
        Assert.Equal("Read this feedback.", detail.FeedbackText);
        Assert.Equal("Graded text", detail.SubmissionText);
        Assert.Empty(detail.Files);
        Assert.Equal("<b>Plain text</b>", (await ReadAsync<InstructorSubmissionDetail>(owner, DetailUrl(pending))).SubmissionText);
        await AssertStatusAsync(owner, DetailUrl(wrongType), HttpStatusCode.NotFound);
        foreach (var query in new[] { "?status=accepted", "?pageNumber=0", "?pageSize=101", "?pageNumber=x", "?pageSize=100&pageNumber=2147483647" })
            await AssertStatusAsync(owner, List + query, HttpStatusCode.BadRequest);
        await AssertStatusAsync(owner, Pending + "?count=0", HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ReviewAndDownloadRequireRoleOwnershipFinalizationAndExactLiveAttachment()
    {
        await using var fixture = new WorkspaceData(api);
        await fixture.SeedAsync();
        await using var db = await api.OpenDbAsync();
        var assignment = CreateAssignment(fixture.SecondActivity.Id);
        db.Assignments.Add(assignment);
        db.Enrollments.Add(new Enrollment { CourseId = fixture.Course.Id, UserId = fixture.Unenrolled.Id });
        await db.SaveChangesAsync();

        using var owner = await fixture.LoginAsync(fixture.Owner);
        using var student = await fixture.LoginAsync(fixture.Student);
        using var peer = await fixture.LoginAsync(fixture.Unenrolled);
        using var unrelated = await fixture.LoginAsync(fixture.OtherInstructor);
        using var anonymous = api.CreateClient();
        using var admin = await LoginAsAdminAsync(fixture);

        var payload = Encoding.UTF8.GetBytes("Results line 1\nResults line 2");
        var activityUrl = $"/api/assignment/{api.Encode(fixture.SecondActivity.Id)}";
        using var fileContent = new ByteArrayContent(payload);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using var multipart = new MultipartFormDataContent();
        multipart.Add(fileContent, "file", "student report.txt");
        using var upload = await SendWithTokenAsync(student, HttpMethod.Post, activityUrl + "/upload", multipart);
        upload.EnsureSuccessStatusCode();
        var file = (await upload.Content.ReadFromJsonAsync<AssignmentFileResponse>())!.FileInfo;
        var submission = await db.AssignmentSubmissions.SingleAsync(s => s.AssignmentId == assignment.Id && s.UserId == fixture.Student.Id);
        var detailUrl = DetailUrl(submission);
        var downloadUrl = detailUrl + "/files/" + file.Id;
        var genericUrl = "/api/file/" + file.Id;
        await AssertStatusAsync(student, genericUrl, HttpStatusCode.OK);
        await AssertStatusAsync(owner, detailUrl, HttpStatusCode.NotFound);
        await AssertStatusAsync(owner, downloadUrl, HttpStatusCode.NotFound);
        Assert.Empty((await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(owner, List)).Data);
        Assert.Empty(await ReadAsync<InstructorSubmissionSummary[]>(owner, Pending));

        using var finalized = await SendWithTokenAsync(student, HttpMethod.Post, activityUrl + "/submit",
            JsonContent.Create(new SubmissionRequest("Final work")));
        finalized.EnsureSuccessStatusCode();
        var review = await ReadAsync<InstructorSubmissionDetail>(owner, detailUrl);
        Assert.Equal("Final work", review.SubmissionText);
        Assert.Null(review.Score);
        Assert.Null(review.FeedbackText);
        Assert.Equal(new InstructorSubmissionFile(file.Id, "student report.txt", "text/plain", payload.Length), Assert.Single(review.Files));
        using (var response = await owner.GetAsync(detailUrl))
        {
            Assert.True(response.Headers.CacheControl?.Private);
            Assert.True(response.Headers.CacheControl?.NoStore);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(4, json.RootElement.GetProperty("files")[0].EnumerateObject().Count());
        }
        using (var response = await owner.GetAsync(downloadUrl))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(payload, await response.Content.ReadAsByteArrayAsync());
            Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("student report.txt", response.Content.Headers.ContentDisposition?.FileNameStar);
            Assert.True(response.Headers.CacheControl?.Private);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
        using (var range = new HttpRequestMessage(HttpMethod.Get, downloadUrl))
        {
            range.Headers.Range = new RangeHeaderValue(0, 2);
            using var partial = await owner.SendAsync(range);
            Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
            Assert.Equal(payload[..3], await partial.Content.ReadAsByteArrayAsync());
        }

        foreach (var url in new[] { List, Pending, detailUrl, downloadUrl })
        {
            await AssertStatusAsync(anonymous, url, HttpStatusCode.Unauthorized);
            await AssertStatusAsync(student, url, HttpStatusCode.Forbidden);
            await AssertStatusAsync(peer, url, HttpStatusCode.Forbidden);
        }
        foreach (var nonOwner in new[] { unrelated, admin })
        {
            Assert.Empty((await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(nonOwner, List)).Data);
            Assert.Empty(await ReadAsync<InstructorSubmissionSummary[]>(nonOwner, Pending));
            await AssertStatusAsync(nonOwner, detailUrl, HttpStatusCode.NotFound);
            await AssertStatusAsync(nonOwner, downloadUrl, HttpStatusCode.NotFound);
        }
        await AssertStatusAsync(owner, genericUrl, HttpStatusCode.NotFound);
        await AssertStatusAsync(peer, genericUrl, HttpStatusCode.NotFound);
        await AssertStatusAsync(anonymous, genericUrl, HttpStatusCode.NotFound);
        await AssertStatusAsync(student, genericUrl, HttpStatusCode.OK);

        var otherSubmission = new AssignmentSubmission
        {
            AssignmentId = assignment.Id, UserId = fixture.Unenrolled.Id, SubmittedOn = DateTime.UtcNow
        };
        db.AssignmentSubmissions.Add(otherSubmission);
        await db.SaveChangesAsync();
        await AssertStatusAsync(owner, DetailUrl(otherSubmission) + "/files/" + file.Id, HttpStatusCode.NotFound);
        await AssertStatusAsync(owner, detailUrl + "/files/" + api.Encode(0), HttpStatusCode.NotFound);
        await AssertStatusAsync(owner, Root + "/" + api.Encode(0), HttpStatusCode.NotFound);
        await AssertStatusAsync(owner, detailUrl + "/files/%21", HttpStatusCode.BadRequest);

        var link = await db.AssignmentFiles.Include(f => f.File).SingleAsync(f => f.SubmissionId == submission.Id);
        link.File.UserId = fixture.Unenrolled.Id;
        await db.SaveChangesAsync();
        Assert.Empty((await ReadAsync<InstructorSubmissionDetail>(owner, detailUrl)).Files);
        await AssertStatusAsync(owner, downloadUrl, HttpStatusCode.NotFound);
        link.File.UserId = fixture.Student.Id;

        foreach (var hide in new Action<bool>[] { deleted => link.IsDeleted = deleted, deleted => link.File.IsDeleted = deleted })
        {
            hide(true);
            await db.SaveChangesAsync();
            Assert.Empty((await ReadAsync<InstructorSubmissionDetail>(owner, detailUrl)).Files);
            await AssertStatusAsync(owner, downloadUrl, HttpStatusCode.NotFound);
            hide(false);
            await db.SaveChangesAsync();
        }

        var course = await db.Courses.SingleAsync(c => c.Id == fixture.Course.Id);
        var module = await db.CourseModules.SingleAsync(m => m.Id == fixture.MainModule.Id);
        var activity = await db.CourseActivities.SingleAsync(a => a.Id == fixture.SecondActivity.Id);
        var enrollment = await db.Enrollments.SingleAsync(e => e.CourseId == fixture.Course.Id && e.UserId == fixture.Student.Id);
        course.IsPublished = module.IsPublished = activity.IsPublished = false;
        assignment.CloseDate = DateTime.UtcNow.AddDays(-1);
        enrollment.IsDeleted = true;
        await db.SaveChangesAsync();
        Assert.Equal(2, (await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(owner, List)).MaxCount);
        Assert.Equal(2, (await ReadAsync<InstructorStatsResponse>(owner, "/api/dashboard/instructor")).PendingSubmissions);
        await AssertStatusAsync(owner, detailUrl, HttpStatusCode.OK);
        await AssertStatusAsync(owner, downloadUrl, HttpStatusCode.OK);
        await AssertStatusAsync(student, genericUrl, HttpStatusCode.NotFound);
        await AssertStatusAsync(student, activityUrl + "/submission/student-self", HttpStatusCode.NotFound);

        foreach (var (hide, count) in new (Action<bool>, int)[]
        {
            (deleted => submission.IsDeleted = deleted, 1),
            (deleted => assignment.IsDeleted = deleted, 0),
            (deleted => activity.IsDeleted = deleted, 0),
            (deleted => module.IsDeleted = deleted, 0),
            (deleted => course.IsDeleted = deleted, 0)
        })
        {
            hide(true);
            await db.SaveChangesAsync();
            Assert.Equal(count, (await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(owner, List)).MaxCount);
            await AssertStatusAsync(owner, detailUrl, HttpStatusCode.NotFound);
            await AssertStatusAsync(owner, downloadUrl, HttpStatusCode.NotFound);
            hide(false);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task RetiredOperationsDoNotReturnOrMutatePersistedSubmissionData()
    {
        await using var fixture = new WorkspaceData(api);
        await fixture.SeedAsync();
        await using var db = await api.OpenDbAsync();
        var assignment = CreateAssignment(fixture.SecondActivity.Id);
        var submission = new AssignmentSubmission
        {
            Assignment = assignment, UserId = fixture.Student.Id, SubmittedOn = DateTime.UtcNow, SubmissionText = "Private work",
            Grade = new AssignmentGrade { GraderId = fixture.Owner.Id, Score = 75, FeedbackText = "Private grade" }
        };
        var pending = new AssignmentSubmission
        {
            Assignment = assignment, UserId = fixture.Unenrolled.Id, SubmittedOn = DateTime.UtcNow
        };
        db.AddRange(submission, pending);
        await db.SaveChangesAsync();
        var gradeId = submission.Grade.Id;
        using var owner = await fixture.LoginAsync(fixture.Owner);
        using var student = await fixture.LoginAsync(fixture.Student);
        using var unrelated = await fixture.LoginAsync(fixture.OtherInstructor);
        var gradeUrl = DetailUrl(submission) + "/grade";
        var activityUrl = $"/api/assignment/{api.Encode(fixture.SecondActivity.Id)}";

        foreach (var (client, method, url) in new[]
        {
            (owner, HttpMethod.Post, DetailUrl(pending) + "/grade"),
            (unrelated, HttpMethod.Put, gradeUrl),
            (student, HttpMethod.Delete, gradeUrl),
        })
        {
            using var response = await SendWithTokenAsync(client, method, url,
                method == HttpMethod.Delete ? null : JsonContent.Create(new AssignmentGradeRequest(12, "Changed")));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        foreach (var url in new[] { gradeUrl, Root + "/student-self-grades", Root + "/pending/student",
            activityUrl + "/grades/instructor", activityUrl + "/grades/",
            activityUrl + "/submission/instructor-list", activityUrl + "/submission/instructor-graded",
            activityUrl + "/submission/instructor-ungraded" })
        {
            await AssertStatusAsync(student, url, HttpStatusCode.NotFound);
            await AssertStatusAsync(owner, url, HttpStatusCode.NotFound);
        }

        var grade = await db.AssignmentGrades.IgnoreQueryFilters().AsNoTracking().SingleAsync(g => g.Id == gradeId);
        Assert.False(grade.IsDeleted);
        Assert.Equal(75m, grade.Score);
        Assert.Equal("Private grade", grade.FeedbackText);
        Assert.False(await db.AssignmentGrades.IgnoreQueryFilters().AnyAsync(g => g.SubmissionId == pending.Id));
        var own = await ReadAsync<SubmissionDetailResponse>(student, activityUrl + "/submission/student-self");
        Assert.Equal(75m, own.Score);
        Assert.Equal("Private work", own.SubmissionText);
    }

    private async Task<HttpClient> LoginAsAdminAsync(WorkspaceData fixture)
    {
        // Mint a real Admin token for a fixture user already covered by fixture cleanup.
        await using var db = await api.OpenDbAsync();
        var user = await db.Users.SingleAsync(u => u.Id == fixture.Unenrolled.Id);
        user.Role = UserRoles.Admin;
        await db.SaveChangesAsync();
        try
        {
            return await fixture.LoginAsync(user);
        }
        finally
        {
            user.Role = UserRoles.Student;
            await db.SaveChangesAsync();
        }
    }

    private static Assignment CreateAssignment(long activityId) => new()
    {
        ActivityId = activityId, SubmissionType = SubmissionType.Both, InstructionsMD = "Attach work.",
        AllowedExtensions = [".txt"], MaxFileSizeKb = 1, MaxFileCount = 2
    };

    private string DetailUrl(AssignmentSubmission submission) => Root + "/" + api.Encode(submission.Id);

    private static async Task<T> ReadAsync<T>(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<T>(url))!;

    private static async Task AssertStatusAsync(HttpClient client, string url, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendWithTokenAsync(
        HttpClient client, HttpMethod method, string url, HttpContent? content)
    {
        var token = (await client.GetFromJsonAsync<JsonElement>("/api/antiforgery/token")).GetProperty("token").GetString()!;
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }
}
