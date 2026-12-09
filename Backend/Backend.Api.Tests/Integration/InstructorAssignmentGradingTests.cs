using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Submissions;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assignments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Users;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class InstructorAssignmentGradingTests(WorkspaceApiFactory api)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationHidesStudentDraftAndGradeButPreservesHistoricalReview(bool moduleOnly)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAssignmentAsync(data);
        using var student = await data.LoginAsync(data.Student);
        using var peer = await data.LoginAsync(data.Unenrolled);
        using var owner = await data.LoginAsync(data.Owner);
        var finalized = await FinalizeAsync(data, assignment, student);
        var token = await TokenAsync(owner);
        using var gradeReply = await SendAsync(owner, HttpMethod.Post, GradeUrl(finalized.Id), token, new { score = 82.25 });
        var grade = await ReadAsync<AssignmentGradeResponse>(gradeReply);
        long draftId;
        await using (var db = await api.OpenDbAsync())
        {
            var draft = new AssignmentSubmission { AssignmentId = assignment.Id, UserId = data.Unenrolled.Id, SubmissionText = "Preserved draft" };
            db.AssignmentSubmissions.Add(draft);
            await db.SaveChangesAsync();
            draftId = draft.Id;
        }

        var selfUrl = ActivityUrl(data) + "/submission/student-self";
        var moduleId = api.Encode(data.MainModule.Id);
        if (moduleOnly)
            Assert.False((await InstructorModuleManagementTests.PublishAsync(owner, token, moduleId, false)).IsPublished);
        else
            await InstructorCourseManagementTests.ExpectAsync(
                InstructorCourseManagementTests.SendAsync(owner, HttpMethod.Post, data.CourseUrl + "/unpublish", token), HttpStatusCode.OK);
        await InstructorCourseManagementTests.ExpectAsync(student.GetAsync(ActivityUrl(data)), HttpStatusCode.NotFound);
        await InstructorCourseManagementTests.ExpectAsync(student.GetAsync(selfUrl), HttpStatusCode.NotFound);
        await InstructorCourseManagementTests.ExpectAsync(peer.GetAsync(selfUrl), HttpStatusCode.NotFound);
        await InstructorCourseManagementTests.ExpectAsync(owner.GetAsync(ReviewUrl(finalized.Id)), HttpStatusCode.OK);

        if (moduleOnly)
            Assert.True((await InstructorModuleManagementTests.PublishAsync(owner, token, moduleId, true)).IsPublished);
        else
            await InstructorCourseManagementTests.ExpectAsync(
                InstructorCourseManagementTests.SendAsync(owner, HttpMethod.Post, data.CourseUrl + "/publish", token), HttpStatusCode.OK);
        await InstructorCourseManagementTests.ExpectAsync(student.GetAsync(ActivityUrl(data)), HttpStatusCode.OK);
        using var restoredDraft = await peer.GetAsync(selfUrl);
        restoredDraft.EnsureSuccessStatusCode();
        Assert.Contains("Preserved draft", await restoredDraft.Content.ReadAsStringAsync());
        using var restoredGrade = await student.GetAsync(selfUrl);
        restoredGrade.EnsureSuccessStatusCode();
        Assert.Contains("82.25", await restoredGrade.Content.ReadAsStringAsync());
        Assert.Equal(grade.Id, api.Encode((await ReadStoredGradeAsync(finalized.Id)).Id));

        await using var fresh = await api.OpenDbAsync();
        Assert.Null((await fresh.AssignmentSubmissions.SingleAsync(s => s.Id == draftId)).SubmittedOn);
        Assert.True((await fresh.CourseActivities.SingleAsync(a => a.Id == assignment.ActivityId)).IsPublished);
        Assert.True((await fresh.CourseModules.SingleAsync(m => m.Id == data.MainModule.Id)).IsPublished);
        Assert.False((await fresh.CourseModules.SingleAsync(m => m.Id == data.DraftModule.Id)).IsPublished);
        Assert.Equal(2, await fresh.Enrollments.CountAsync(e => e.CourseId == data.Course.Id));
    }

    [Fact]
    public async Task GradesPersistAsOneRecordAndOnlyTheSubmittingStudentCanReadThem()
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAssignmentAsync(data);
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var peer = await data.LoginAsync(data.Unenrolled);
        var submission = await FinalizeAsync(data, assignment, student);
        var url = GradeUrl(submission.Id);
        var token = await TokenAsync(owner);
        var ownUri = ActivityUrl(data) + "/submission/student-self";

        using var absent = await SendAsync(owner, HttpMethod.Put, url, token, new { score = 50 });
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);

        const string feedback = "<b>Plain text</b>\nSecond line.";
        using var created = await SendAsync(owner, HttpMethod.Post, url, token, new { score = 0, feedbackText = feedback });
        var grade = await ReadAsync<AssignmentGradeResponse>(created);
        Assert.Equal(0, grade.Score);
        Assert.Equal(api.Encode(submission.Id), grade.SubmissionId);
        Assert.Equal(api.Encode(data.Owner.Id), grade.GraderId);
        Assert.Equal(0, (await ReadAsync<SubmissionDetailResponse>(student, ownUri)).Score);
        Assert.Equal(feedback, (await ReadAsync<SubmissionDetailResponse>(student, ownUri)).FeedbackText);
        Assert.Null((await ReadAsync<SubmissionDetailResponse>(peer, ownUri)).Score);
        Assert.Null((await ReadAsync<SubmissionDetailResponse>(peer, ownUri)).FeedbackText);

        var detail = await ReadAsync<InstructorSubmissionDetail>(owner, ReviewUrl(submission.Id));
        Assert.Equal("graded", detail.Submission.Status);
        Assert.Equal(0, detail.Score);
        Assert.Equal(feedback, detail.FeedbackText);
        Assert.Empty(await ReadAsync<InstructorSubmissionSummary[]>(owner, "/api/assignment-submission/pending/instructor"));
        var graded = await ReadAsync<PaginatedResponse<InstructorSubmissionSummary>>(owner, "/api/assignment-submission/instructor?status=graded");
        Assert.Equal(grade.SubmissionId, Assert.Single(graded.Data).SubmissionId);

        var original = await ReadStoredGradeAsync(submission.Id);
        Assert.Equal(api.Encode(original.Id), grade.Id);
        // A legacy grade can have a different attributed grader. Correction preserves that attribution.
        await using (var db = await api.OpenDbAsync())
        {
            await db.AssignmentGrades.Where(g => g.Id == original.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.GraderId, data.OtherInstructor.Id));
        }

        using var corrected = await SendAsync(owner, HttpMethod.Put, url, token, new { score = 72.25m, feedbackText = "" });
        var correctedGrade = await ReadAsync<AssignmentGradeResponse>(corrected);
        Assert.Equal(grade.Id, correctedGrade.Id);
        Assert.Equal(grade.SubmissionId, correctedGrade.SubmissionId);
        Assert.Equal(api.Encode(data.OtherInstructor.Id), correctedGrade.GraderId);
        Assert.Equal(72.25m, correctedGrade.Score);
        Assert.Null(correctedGrade.FeedbackText);
        var stored = await ReadStoredGradeAsync(submission.Id);
        Assert.Equal(original.CreatedAt, stored.CreatedAt);
        Assert.True(stored.UpdatedAt > original.UpdatedAt);

        using var maximum = await SendAsync(owner, HttpMethod.Put, url, token, new { score = 100, feedbackText = (string?)null });
        Assert.Equal(100, (await ReadAsync<AssignmentGradeResponse>(maximum)).Score);
        using var reopened = await data.LoginAsync(data.Student);
        var restored = await ReadAsync<SubmissionDetailResponse>(reopened, ownUri);
        Assert.Equal(100, restored.Score);
        Assert.Null(restored.FeedbackText);
        Assert.Equal("graded", restored.Status);
        Assert.Equal("Student response", restored.SubmissionText);
    }

    [Fact]
    public async Task InvalidOrUnauthorizedRequestsPreserveGrades()
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAssignmentAsync(data);
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var unrelated = await data.LoginAsync(data.OtherInstructor);
        using var anonymous = api.CreateClient();
        var submission = await FinalizeAsync(data, assignment, student);
        var url = GradeUrl(submission.Id);
        var token = await TokenAsync(owner);
        var invalid = new[] { "{}", "{\"score\":null}", "{\"score\":-1}", "{\"score\":100.01}", "{\"score\":0.001}",
            "{\"score\":1.00000000000000000000000000101}", JsonSerializer.Serialize(new { score = 10, feedbackText = new string('a', 4001) }) };
        foreach (var payload in invalid)
        {
            using var response = await SendAsync(owner, HttpMethod.Post, url, token, payload);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var missing = await SendAsync(owner, HttpMethod.Post, url, null, new { score = 10 });
        using var invalidToken = await SendAsync(owner, HttpMethod.Post, url, "invalid-token", new { score = 10 });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidToken.StatusCode);
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.AssignmentGrades.AnyAsync(g => g.SubmissionId == submission.Id));

        using var created = await SendAsync(owner, HttpMethod.Post, url, token, new { score = 55, feedbackText = "Keep" });
        created.EnsureSuccessStatusCode();
        foreach (var payload in invalid)
        {
            using var response = await SendAsync(owner, HttpMethod.Put, url, token, payload);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        var other = await db.Users.SingleAsync(u => u.Id == data.OtherInstructor.Id);
        other.Role = UserRoles.Admin;
        await db.SaveChangesAsync();
        using var admin = await data.LoginAsync(other);
        foreach (var (caller, callerToken, expected) in new[]
        {
            (unrelated, await TokenAsync(unrelated), HttpStatusCode.NotFound),
            (admin, await TokenAsync(admin), HttpStatusCode.NotFound),
            (student, await TokenAsync(student), HttpStatusCode.Forbidden),
            (anonymous, null, HttpStatusCode.Unauthorized),
        })
        {
            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put })
            {
                using var response = await SendAsync(caller, method, url, callerToken, new { score = 33 });
                Assert.Equal(expected, response.StatusCode);
            }
        }
        using var badId = await SendAsync(owner, HttpMethod.Put, "/api/assignment-submission/%21/grade", token, new { score = 33 });
        using var absent = await SendAsync(owner, HttpMethod.Put, GradeUrl(0), token, new { score = 33 });
        Assert.Equal(HttpStatusCode.BadRequest, badId.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        var stored = await ReadStoredGradeAsync(submission.Id);
        Assert.Equal(55, stored.Score);
        Assert.Equal("Keep", stored.FeedbackText);
    }

    [Fact]
    public async Task HistoricalGradesUseTheSameLiveFinalizedOwnershipPredicateAsReview()
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAssignmentAsync(data);
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var submission = await FinalizeAsync(data, assignment, student);
        await using var db = await api.OpenDbAsync();
        var enrolled = await db.Enrollments.SingleAsync(e => e.CourseId == data.Course.Id && e.UserId == data.Student.Id);
        var chain = await db.Assignments.Include(a => a.Activity.Module.Course).SingleAsync(a => a.Id == assignment.Id);
        var row = await db.AssignmentSubmissions.Include(s => s.User).SingleAsync(s => s.Id == submission.Id);
        var submittedOn = row.SubmittedOn;
        row.SubmittedOn = null;
        await db.SaveChangesAsync();
        var token = await TokenAsync(owner);
        var url = GradeUrl(row.Id);
        using var draft = await SendAsync(owner, HttpMethod.Post, url, token, new { score = 0 });
        Assert.Equal(HttpStatusCode.NotFound, draft.StatusCode);
        row.SubmittedOn = submittedOn;
        chain.Activity.IsPublished = chain.Activity.Module.IsPublished = chain.Activity.Module.Course.IsPublished = false;
        chain.CloseDate = DateTime.UtcNow.AddDays(-1);
        enrolled.IsDeleted = true;
        await db.SaveChangesAsync();

        using var historical = await SendAsync(owner, HttpMethod.Post, url, token, new { score = 0 });
        historical.EnsureSuccessStatusCode();
        using var own = await student.GetAsync(ActivityUrl(data) + "/submission/student-self");
        Assert.Equal(HttpStatusCode.NotFound, own.StatusCode);

        foreach (var toggle in new Action<bool>[] { value => row.IsDeleted = value, value => row.User.IsDeleted = value,
            value => chain.IsDeleted = value, value => chain.Activity.IsDeleted = value,
            value => chain.Activity.Module.IsDeleted = value, value => chain.Activity.Module.Course.IsDeleted = value,
            value => chain.Activity.Type = value ? ActivityType.Lesson : ActivityType.Assignment })
        {
            toggle(true);
            await db.SaveChangesAsync();
            using var denied = await SendAsync(owner, HttpMethod.Put, url, token, new { score = 55 });
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            toggle(false);
            await db.SaveChangesAsync();
        }
        Assert.Equal(0, (await ReadStoredGradeAsync(submission.Id)).Score);
    }

    [Fact]
    public async Task SimultaneousAndRepeatedCreatesReturnOneGradeAndConflict()
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAssignmentAsync(data);
        using var first = await data.LoginAsync(data.Owner);
        using var second = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var submission = await FinalizeAsync(data, assignment, student);
        var url = GradeUrl(submission.Id);
        var firstToken = await TokenAsync(first);
        var secondToken = await TokenAsync(second);

        var both = await Task.WhenAll(
            SendAsync(first, HttpMethod.Post, url, firstToken, new { score = 25 }),
            SendAsync(second, HttpMethod.Post, url, secondToken, new { score = 85 }));
        using var firstResult = both[0];
        using var secondResult = both[1];
        var winner = Assert.Single(both, result => result.StatusCode == HttpStatusCode.OK);
        Assert.Single(both, result => result.StatusCode == HttpStatusCode.Conflict);
        var grade = await ReadAsync<AssignmentGradeResponse>(winner);
        using var repeated = await SendAsync(first, HttpMethod.Post, url, firstToken, new { score = 99 });
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        var saved = await ReadStoredGradeAsync(submission.Id);
        Assert.Equal(grade.Score, saved.Score);
        Assert.Equal(grade.Id, api.Encode(saved.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GradeAndStudentDeletionRespectEitherLockOrder(bool gradeFirst)
    {
        await using var data = new WorkspaceData(api);
        var assignment = await SeedAssignmentAsync(data);
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var submission = await FinalizeAsync(data, assignment, student);
        var token = await TokenAsync(owner);

        await using var db = await api.OpenDbAsync();
        await using var blocker = await db.Database.BeginTransactionAsync();
        await AssignmentSubmissionLock.AcquireAsync(db, assignment.ActivityId, data.Student.Id, CancellationToken.None);

        Task<HttpResponseMessage> Grade() => SendAsync(owner, HttpMethod.Post, GradeUrl(submission.Id), token, new { score = 42 });
        Task<HttpResponseMessage> Delete() => student.DeleteAsync(ActivityUrl(data) + "/submit");
        var first = gradeFirst ? Grade() : Delete();
        await WaitForLockWaitersAsync(db, 1);
        var second = gradeFirst ? Delete() : Grade();
        await WaitForLockWaitersAsync(db, 2);
        await blocker.CommitAsync();
        var results = await Task.WhenAll(first, second);
        using var firstResult = results[0];
        using var secondResult = results[1];
        Assert.Equal(HttpStatusCode.OK, firstResult.StatusCode);
        Assert.Equal(gradeFirst ? HttpStatusCode.BadRequest : HttpStatusCode.NotFound, secondResult.StatusCode);
        var saved = await db.AssignmentSubmissions.IgnoreQueryFilters().SingleAsync(s => s.Id == submission.Id);
        Assert.Equal(!gradeFirst, saved.IsDeleted);
        Assert.Equal(gradeFirst, await db.AssignmentGrades.IgnoreQueryFilters().AnyAsync(g => g.SubmissionId == submission.Id));
    }

    private static async Task WaitForLockWaitersAsync(AppDbContext db, int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (true)
        {
            var waiters = await db.Database.SqlQueryRaw<int>("""
                SELECT count(*)::int AS "Value"
                FROM pg_locks held
                JOIN pg_locks waiting USING (locktype, database, classid, objid, objsubid)
                WHERE held.pid = pg_backend_pid() AND held.locktype = 'advisory'
                  AND held.granted AND NOT waiting.granted
                """).SingleAsync(timeout.Token);
            if (waiters == count) return;
            await Task.Delay(25, timeout.Token);
        }
    }

    private async Task<Assignment> SeedAssignmentAsync(WorkspaceData data)
    {
        await data.SeedAsync();
        await using var db = await api.OpenDbAsync();
        var assignment = new Assignment { ActivityId = data.SecondActivity.Id, SubmissionType = SubmissionType.Text, InstructionsMD = "Respond." };
        db.Assignments.Add(assignment);
        db.Enrollments.Add(new Enrollment { CourseId = data.Course.Id, UserId = data.Unenrolled.Id });
        await db.SaveChangesAsync();
        return assignment;
    }

    private async Task<AssignmentSubmission> FinalizeAsync(WorkspaceData data, Assignment assignment, HttpClient student)
    {
        using var submitted = await SendAsync(student, HttpMethod.Post, ActivityUrl(data) + "/submit", await TokenAsync(student),
            new { submissionText = "Student response" });
        submitted.EnsureSuccessStatusCode();
        await using var db = await api.OpenDbAsync();
        return await db.AssignmentSubmissions.SingleAsync(s => s.AssignmentId == assignment.Id && s.UserId == data.Student.Id);
    }

    private async Task<AssignmentGrade> ReadStoredGradeAsync(long submissionId)
    {
        await using var db = await api.OpenDbAsync();
        return await db.AssignmentGrades.SingleAsync(g => g.SubmissionId == submissionId);
    }

    private string ActivityUrl(WorkspaceData data) => "/api/assignment/" + api.Encode(data.SecondActivity.Id);
    private string ReviewUrl(long id) => "/api/assignment-submission/" + api.Encode(id);
    private string GradeUrl(long id) => ReviewUrl(id) + "/grade";

    private static async Task<string> TokenAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/antiforgery/token")).GetProperty("token").GetString()!;

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? token, object body)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = body is string raw ? new StringContent(raw, Encoding.UTF8, "application/json") : JsonContent.Create(body)
        };
        if (token is not null) request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static async Task<T> ReadAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        return await ReadAsync<T>(response);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
