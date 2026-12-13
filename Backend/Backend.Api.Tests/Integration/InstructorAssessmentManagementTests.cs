using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;
using static Backend.Api.Tests.Integration.InstructorModuleManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class InstructorAssessmentManagementTests(WorkspaceApiFactory api)
{
    [Fact]
    public async Task DraftRequiresActualOwnershipLiveAssociationsAndAntiforgery()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var admin = await data.LoginAsync(await data.AddAdminAsync());
        using var student = await data.LoginAsync(data.Student);
        using var anonymous = api.CreateClient();
        var csrf = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var operation = Guid.NewGuid();
        var item = await ReadAsync<ManagedAssessmentResponse>(Create(owner, csrf, module, Request(operation)));
        Assert.False(item.IsPublished);
        Assert.False(item.PasswordRequired);
        Assert.Equal(30, item.TimeLimitMinutes);
        Assert.Equal(1, item.MaxAttempts);
        Assert.True(item.ShowResults);
        Assert.Equivalent(item, await ReadAsync<ManagedAssessmentResponse>(owner.GetAsync(Detail(item.Id))));

        async Task Denied(HttpClient caller, HttpStatusCode status)
        {
            var token = status == HttpStatusCode.Unauthorized ? csrf : await CsrfAsync(caller);
            await ExpectAsync(caller.GetAsync(Detail(item.Id)), status);
            await ExpectAsync(caller.GetAsync(Recovery(module, operation)), status);
            await ExpectAsync(Create(caller, token, module, Request(Guid.NewGuid())), status);
            await ExpectAsync(Edit(caller, token, item.Id, new { title = "Denied" }), status);
        }

        await Denied(anonymous, HttpStatusCode.Unauthorized);
        await Denied(student, HttpStatusCode.Forbidden);
        await Denied(other, HttpStatusCode.NotFound);
        await Denied(admin, HttpStatusCode.NotFound);
        await ExpectAsync(Create(owner, null, module, Request(Guid.NewGuid())), HttpStatusCode.BadRequest);
        await ExpectAsync(Edit(owner, "invalid", item.Id, new { title = "Denied" }), HttpStatusCode.BadRequest);
        await ExpectAsync(Create(owner, csrf, api.Encode(data.DeletedModule.Id), Request(Guid.NewGuid())), HttpStatusCode.NotFound);
        await ExpectAsync(Create(owner, csrf, "!", Request(Guid.NewGuid())), HttpStatusCode.BadRequest);
        await ExpectAsync(owner.GetAsync(Detail("!")), HttpStatusCode.BadRequest);
        await ExpectAsync(owner.GetAsync($"/api/module/instructor/{module}/assessment-creations/invalid"), HttpStatusCode.BadRequest);
        await ExpectAsync(owner.GetAsync(Detail(api.Encode(data.FirstActivity.Id))), HttpStatusCode.NotFound);
        await ExpectAsync(Edit(owner, csrf, api.Encode(data.FirstActivity.Id), new { title = "Denied" }), HttpStatusCode.NotFound);

        foreach (var url in new[] { Detail(item.Id), Recovery(module, operation), Recovery(module, Guid.NewGuid()) })
        {
            using var response = await owner.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.Private);
            Assert.True(response.Headers.CacheControl.NoStore);
        }
        Assert.Null((await Recover(owner, module, Guid.NewGuid())).Assessment);
        Assert.Empty(await ReadAsync<AssessmentListResponse[]>(student.GetAsync("/api/assessments/")));
        var studentCsrf = await CsrfAsync(student);
        await ExpectAsync(student.GetAsync(StudentUrl(item.Id)), HttpStatusCode.NotFound);
        await ExpectAsync(Start(student, studentCsrf, item.Id), HttpStatusCode.NotFound);

        await using var db = await api.OpenDbAsync();
        await db.CourseModules.Where(m => m.Id == data.MainModule.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.IsDeleted, true));
        await Denied(owner, HttpStatusCode.NotFound);
        await db.CourseModules.IgnoreQueryFilters().Where(m => m.Id == data.MainModule.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsDeleted, false));
        await db.Courses.Where(c => c.Id == data.Course.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true));
        await Denied(owner, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task MixedAppendsRecoverExactIdentityAndShareListAndCountEligibility()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var operation = Guid.NewGuid();
        var lesson = new LessonCreateRequest("Lesson", "", Guid.NewGuid());
        var assignment = new AssignmentCreateRequest(Guid.NewGuid(), "Assignment", "", "Text", null, null, null, null, null, null, null);
        var createdTask = ReadAsync<ManagedAssessmentResponse>(Create(owner, token, module, Request(operation, "  Checkpoint  ")));
        var replayTask = ReadAsync<ManagedAssessmentResponse>(Create(owner, token, module, Request(operation)));
        var lessonTask = ReadAsync<ManagedLessonResponse>(JsonAsync(owner, HttpMethod.Post, $"/api/lesson/{module}", token, lesson));
        var assignmentTask = ReadAsync<ManagedAssignmentResponse>(JsonAsync(owner, HttpMethod.Post,
            $"/api/module/instructor/{module}/assignments", token, assignment));
        await Task.WhenAll(createdTask, replayTask, lessonTask, assignmentTask);
        var saved = await createdTask;
        Assert.Equal(saved, await replayTask);
        Assert.Equal(new[] { 21, 22, 23 }, new[] { saved.OrderIndex, (await lessonTask).OrderIndex, (await assignmentTask).OrderIndex }.Order());
        var edited = await ReadAsync<ManagedAssessmentResponse>(Edit(owner, token, saved.Id, new
        {
            title = "  Updated  ", description = "Instructions\n  ", availableUntil = "2027-01-01T08:00:00.123456+07:00", maxAttempts = 2
        }, saved.Revision));
        Assert.NotEqual(saved.Revision, edited.Revision);
        Assert.Equal(saved with { Title = "Updated", Description = "Instructions\n  ", MaxAttempts = 2,
            AvailableUntil = new DateTime(2027, 1, 1, 1, 0, 0, DateTimeKind.Utc).AddTicks(1_234_560), Revision = edited.Revision }, edited);
        Assert.Equal(edited, (await Recover(owner, module, operation)).Assessment);
        Assert.Equal(edited, await ReadAsync<ManagedAssessmentResponse>(Create(owner, token, module, Request(operation))));
        await ExpectAsync(Create(owner, token, module, Request(operation, "Changed")), HttpStatusCode.Conflict);
        await ExpectAsync(Create(owner, token, module, Request(lesson.CreationOperationId!.Value)), HttpStatusCode.Conflict);
        await ExpectAsync(owner.GetAsync(Recovery(module, assignment.CreationOperationId!.Value)), HttpStatusCode.Conflict);

        await using var db = await api.OpenDbAsync();
        var row = await db.CourseActivities.Include(a => a.Assessment).SingleAsync(a => a.CreationOperationId == operation);
        Assert.NotNull(row.Assessment);
        Assert.Equal(64, row.CreationFingerprint!.Length);
        Assert.Empty(await db.AssessmentQuestions.Where(q => q.AssessmentId == row.Assessment.Id).ToListAsync());
        Assert.Null(row.Assessment.AccessPasswordHash);
        Assert.Equal(1, await db.Assessments.CountAsync(a => a.ActivityId == row.Id));
        var missing = new CourseActivity { ModuleId = data.MainModule.Id, Type = ActivityType.Assessment, OrderIndex = 30, Title = "Missing subtype" };
        var mixed = new CourseActivity { ModuleId = data.MainModule.Id, Type = ActivityType.Assessment, OrderIndex = 31,
            Title = "Mixed subtype", Assessment = new Assessment(), Lesson = new Lesson { ContentMarkdown = "" } };
        db.AddRange(missing, mixed);
        await db.SaveChangesAsync();
        foreach (var malformed in new[] { missing.Id, mixed.Id })
        {
            await ExpectAsync(owner.GetAsync(Detail(api.Encode(malformed))), HttpStatusCode.NotFound);
            await ExpectAsync(Edit(owner, token, api.Encode(malformed), new { title = "Denied" }), HttpStatusCode.NotFound);
        }

        async Task<PaginatedResponse<InstructorActivityResponse>> Page(int n) =>
            await ReadAsync<PaginatedResponse<InstructorActivityResponse>>(owner.GetAsync(
                $"/api/module/instructor/{module}/activities?pageNumber={n}&pageSize=2"));

        var pages = await Task.WhenAll(Page(1), Page(2), Page(3));
        Assert.Equal(new[] { 5, 10, 21, 22, 23 }, pages.SelectMany(page => page.Data).Select(a => a.OrderIndex));
        Assert.All(pages, page => Assert.Equal(5, page.MaxCount));
        Assert.Single(pages.SelectMany(page => page.Data), activity => activity.Id == saved.Id);
        var modules = await ReadAsync<PaginatedResponse<ManagedModuleResponse>>(owner.GetAsync($"/api/course/instructor/{api.Encode(data.Course.Id)}/modules"));
        Assert.Equal(pages[0].MaxCount, Assert.Single(modules.Data, m => m.Id == module).ActivityCount);

        await db.Assessments.Where(a => a.ActivityId == row.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));
        await ExpectAsync(owner.GetAsync(Recovery(module, operation)), HttpStatusCode.Conflict);
        await ExpectAsync(Create(owner, token, module, Request(operation)), HttpStatusCode.Conflict);
        await ExpectAsync(owner.GetAsync(Detail(saved.Id)), HttpStatusCode.NotFound);
        Assert.Equal(4, (await Page(1)).MaxCount);
    }

    [Fact]
    public async Task InvalidRequestsAndSubtypeFailuresLeaveNoPartialChanges()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var operation = Guid.NewGuid();
        await ExpectAsync(Create(owner, token, module, new { creationOperationId = operation, title = "Missing settings" }), HttpStatusCode.BadRequest);
        await ExpectAsync(Create(owner, token, module, new { creationOperationId = operation, title = "Invalid", timeLimitMinutes = 1441,
            maxAttempts = 1, showResults = true }), HttpStatusCode.BadRequest);
        await ExpectAsync(Create(owner, token, module, Request(Guid.Empty)), HttpStatusCode.BadRequest);
        await ExpectAsync(Create(owner, token, module, Request(operation, description: new string('x', 100_001))), HttpStatusCode.BadRequest);
        await ExpectAsync(Create(owner, token, module, Request(operation, description: new string('x', 640 * 1024))),
            HttpStatusCode.RequestEntityTooLarge);
        var original = await ReadAsync<ManagedAssessmentResponse>(Create(owner, token, module, Request(Guid.NewGuid())));
        await ExpectAsync(Edit(owner, token, original.Id, new { title = "Denied", isPublished = true }), HttpStatusCode.BadRequest);
        await ExpectAsync(Edit(owner, token, original.Id, new { title = "Denied", password = "synthetic" }), HttpStatusCode.BadRequest);
        await ExpectAsync(Edit(owner, token, original.Id, new { title = "Denied", description = new string('x', 640 * 1024) }),
            HttpStatusCode.RequestEntityTooLarge);

        const string description = "assessment-it-forced-subtype-failure";
        await using var db = await api.OpenDbAsync();
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE assessments ADD CONSTRAINT assessment_it_forced_failure
            CHECK (description <> 'assessment-it-forced-subtype-failure') NOT VALID
            """);
        try
        {
            await ExpectAsync(Create(owner, token, module, Request(operation, description: description)), HttpStatusCode.InternalServerError);
            Assert.Null((await Recover(owner, module, operation)).Assessment);
            Assert.False(await db.CourseActivities.IgnoreQueryFilters().AnyAsync(a => a.CreationOperationId == operation));
            await ExpectAsync(Edit(owner, token, original.Id, new { title = "Must roll back", description }, original.Revision), HttpStatusCode.InternalServerError);
            Assert.Equal(original, await ReadAsync<ManagedAssessmentResponse>(owner.GetAsync(Detail(original.Id))));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE assessments DROP CONSTRAINT assessment_it_forced_failure");
        }
        var retry = await ReadAsync<ManagedAssessmentResponse>(Create(owner, token, module, Request(operation, description: description)));
        Assert.Equal(original.OrderIndex + 1, retry.OrderIndex);
    }

    [Fact]
    public async Task SettingsPreserveLegacyTimingCredentialsAndHistoricalResults()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var assessment = await SeedPublishedAsync(api, data, 30, minutes: 0, maxAttempts: 150);
        var literal = AssessmentPassword.Hash("Synthetic assessment password")!;
        await using var db = await api.OpenDbAsync();
        await db.Assessments.Where(a => a.Id == assessment.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.AccessPasswordHash, literal));
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await CsrfAsync(owner);
        var studentToken = await CsrfAsync(student);
        var id = api.Encode(assessment.ActivityId);
        await ExpectAsync(owner.GetAsync(Detail(api.Encode(assessment.Id))), HttpStatusCode.NotFound);
        var legacy = await ReadAsync<ManagedAssessmentResponse>(owner.GetAsync(Detail(id)));
        Assert.Equal(0, legacy.TimeLimitMinutes);
        Assert.Equal(150, legacy.MaxAttempts);
        Assert.True(legacy.IsPublished);
        Assert.True(legacy.PasswordRequired);
        await ExpectAsync(Edit(owner, token, id, new { timeLimitMinutes = 0 }, legacy.Revision), HttpStatusCode.BadRequest);
        var metadata = await ReadAsync<ManagedAssessmentResponse>(Edit(owner, token, id, new { title = "Renamed" }, legacy.Revision));
        Assert.Equal(legacy with { Title = "Renamed", Revision = metadata.Revision }, metadata);

        var started = await ReadAsync<AssessmentAttemptResponse>(Start(student, studentToken, id, "Synthetic assessment password"));
        Assert.Null(started.ExpiresAt);
        var attemptUrl = $"{StudentUrl(id)}/attempt/{started.AssessmentAttemptSqid}";
        var active = await ReadAsync<AssessmentAttemptDetailResponse>(student.GetAsync(attemptUrl));
        var question = Assert.Single(active.Questions);
        await ExpectAsync(JsonAsync(student, HttpMethod.Post, $"{attemptUrl}/question/{question.AttemptQuestionSqid}/answer", studentToken,
            new { answerData = new { value = false } }), HttpStatusCode.OK);
        var closed = await ReadAsync<ManagedAssessmentResponse>(Edit(owner, token, id, new
        {
            timeLimitMinutes = 30, maxAttempts = 1, availableUntil = "2026-01-01T00:00:00Z", showResults = false
        }, metadata.Revision));
        Assert.True(closed.PasswordRequired);
        var resumed = await ReadAsync<AssessmentAttemptResponse>(Start(student, studentToken, id));
        Assert.Equal(started.AssessmentAttemptSqid, resumed.AssessmentAttemptSqid);
        Assert.Null(resumed.ExpiresAt);
        var hidden = await ReadAsync<AssessmentAttemptDetailResponse>(JsonAsync(student, HttpMethod.Post, attemptUrl + "/submit", studentToken));
        Assert.Null(hidden.Result);
        await ReadAsync<ManagedAssessmentResponse>(Edit(owner, token, id, new { showResults = true }, closed.Revision));
        var visible = await ReadAsync<AssessmentAttemptDetailResponse>(student.GetAsync(attemptUrl));
        Assert.Equal(new AssessmentAggregateResult(1, 1, 2.5m, 2.5m, 10), visible.Result);
        var persisted = await db.Assessments.AsNoTracking().SingleAsync(a => a.Id == assessment.Id);
        Assert.Equal(literal, persisted.AccessPasswordHash);
        Assert.Null(persisted.AccessPassword);
        Assert.Single(await db.AssessmentAttempts.Where(a => a.AssessmentId == assessment.Id).ToListAsync());
    }

    [Fact]
    public async Task StaleSettingsCannotOverwriteANewerRevisionEvenAfterValuesReturnToTheirOriginalState()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var assessment = await SeedPublishedAsync(api, data, 30);
        var id = api.Encode(assessment.ActivityId);
        var passwordHash = AssessmentPassword.Hash("Synthetic assessment password")!;
        await using var db = await api.OpenDbAsync();
        await db.Assessments.Where(a => a.Id == assessment.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.AccessPasswordHash, passwordHash));
        // Force the wall clock to be behind the stored timestamp for all writes in this test.
        var ahead = DateTime.UtcNow.Date.AddYears(1);
        await db.CourseActivities.Where(a => a.Id == assessment.ActivityId).ExecuteUpdateAsync(s => s.SetProperty(a => a.UpdatedAt, ahead));
        using var owner = await data.LoginAsync(data.Owner);
        using var otherTab = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var ownerToken = await CsrfAsync(owner);
        var otherToken = await CsrfAsync(otherTab);
        var started = await ReadAsync<AssessmentAttemptResponse>(Start(student, await CsrfAsync(student), id, "Synthetic assessment password"));
        var initial = await ReadAsync<ManagedAssessmentResponse>(owner.GetAsync(Detail(id)));

        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, Detail(id), ownerToken, new { title = "Missing revision" }),
            HttpStatusCode.PreconditionRequired);
        var titleOnly = await ReadAsync<ManagedAssessmentResponse>(Edit(owner, ownerToken, id, new { title = "New title" }, initial.Revision));
        Assert.NotEqual(initial.Revision, titleOnly.Revision);
        await ExpectAsync(Edit(otherTab, otherToken, id, new { timeLimitMinutes = 25 }, initial.Revision), HttpStatusCode.PreconditionFailed);
        Assert.Equal(titleOnly, await ReadAsync<ManagedAssessmentResponse>(owner.GetAsync(Detail(id))));

        var restored = await ReadAsync<ManagedAssessmentResponse>(Edit(owner, ownerToken, id, new { title = initial.Title }, titleOnly.Revision));
        Assert.Equal(initial with { Revision = restored.Revision }, restored);
        Assert.NotEqual(initial.Revision, restored.Revision);
        var competing = await Task.WhenAll(
            Edit(owner, ownerToken, id, new { timeLimitMinutes = 50 }, restored.Revision),
            Edit(otherTab, otherToken, id, new { timeLimitMinutes = 60 }, restored.Revision));
        using var winner = Assert.Single(competing, r => r.StatusCode == HttpStatusCode.OK);
        using var loser = Assert.Single(competing, r => r.StatusCode == HttpStatusCode.PreconditionFailed);
        var committed = await winner.Content.ReadFromJsonAsync<ManagedAssessmentResponse>();
        Assert.NotNull(committed);
        Assert.NotEqual(restored.Revision, committed.Revision);
        await ExpectAsync(Edit(owner, ownerToken, id, new { title = "Delayed", timeLimitMinutes = 25 }, initial.Revision),
            HttpStatusCode.PreconditionFailed);
        Assert.Equal(committed, await ReadAsync<ManagedAssessmentResponse>(owner.GetAsync(Detail(id))));

        var activity = await db.CourseActivities.AsNoTracking().SingleAsync(a => a.Id == assessment.ActivityId);
        Assert.Equal(ahead.AddTicks(3 * TimeSpan.TicksPerMicrosecond), activity.UpdatedAt);
        var source = await db.Assessments.AsNoTracking().SingleAsync(a => a.Id == assessment.Id);
        Assert.Equal(passwordHash, source.AccessPasswordHash);
        Assert.Null(source.AccessPassword);
        var attempt = await db.AssessmentAttempts.AsNoTracking().Include(a => a.Questions).SingleAsync(a => a.AssessmentId == assessment.Id);
        Assert.Equal(started.AssessmentAttemptSqid, api.Encode(attempt.Id));
        Assert.InRange((attempt.ExpiresAt!.Value - started.ExpiresAt!.Value).Duration().Ticks, 0, 9);
        Assert.Equal(2.5m, Assert.Single(attempt.Questions).Points);
    }

    internal static async Task<Assessment> SeedPublishedAsync(WorkspaceApiFactory api, WorkspaceData data,
        int order, double minutes = 10, int maxAttempts = 1, long activityId = 0)
    {
        await using var db = await api.OpenDbAsync();
        var activity = new CourseActivity { Id = activityId, ModuleId = data.MainModule.Id, Type = ActivityType.Assessment,
            IsPublished = true, OrderIndex = order, Title = "Published settings fixture" };
        db.CourseActivities.Add(activity);
        await db.SaveChangesAsync();
        var assessment = new Assessment
        {
            Id = 1_000_000_000_000 + activity.Id, ActivityId = activity.Id, TimeLimitMinutes = minutes, MaxAttempts = maxAttempts,
            Questions = [new AssessmentQuestion { OrderIndex = 0, Points = 2.5m, Text = "False?", QuestionType = QuestionType.TrueFalse,
                QuestionData = JsonDocument.Parse("""{"correctAnswer":false}""") }]
        };
        db.Assessments.Add(assessment);
        await db.SaveChangesAsync();
        return assessment;
    }

    private static object Request(Guid operation, string title = "Checkpoint", string description = "") => new
    {
        creationOperationId = operation, title, description, timeLimitMinutes = 30, maxAttempts = 1, showResults = true
    };

    internal static string Detail(string id) => $"/api/assessment/instructor/{id}";
    internal static string StudentUrl(string id) => $"/api/assessments/{id}";
    private static string Recovery(string module, Guid operation) => $"/api/module/instructor/{module}/assessment-creations/{operation}";
    private static Task<AssessmentCreationRecoveryResponse> Recover(HttpClient client, string module, Guid operation) =>
        ReadAsync<AssessmentCreationRecoveryResponse>(client.GetAsync(Recovery(module, operation)));
    private static Task<HttpResponseMessage> Create(HttpClient client, string? token, string module, object body) =>
        JsonAsync(client, HttpMethod.Post, $"/api/module/instructor/{module}/assessments", token, body);
    internal static Task<HttpResponseMessage> Edit(HttpClient client, string token, string id, object body,
        string revision = "0000000000000000")
    {
        var request = JsonSerializer.SerializeToNode(body, JsonSerializerOptions.Web)!.AsObject();
        request["expectedRevision"] = revision;
        return JsonAsync(client, HttpMethod.Put, Detail(id), token, request);
    }
    internal static Task<HttpResponseMessage> Start(HttpClient client, string token, string id, string? password = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, StudentUrl(id) + "/start")
        {
            Content = JsonContent.Create(new { password })
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        return SendAsync(client, request, ct);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct)
    {
        using (request) return await client.SendAsync(request, ct);
    }
}
