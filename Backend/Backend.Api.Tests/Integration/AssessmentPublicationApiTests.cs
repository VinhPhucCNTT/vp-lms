using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Content;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Microsoft.EntityFrameworkCore;
using static Backend.Api.Tests.Integration.InstructorAssessmentManagementTests;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;
using static Backend.Api.Tests.Integration.InstructorModuleManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed partial class AssessmentPublicationApiTests(WorkspaceApiFactory api)
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private static readonly object FalseQuestion = new { type = "TrueFalse", prompt = "Boolean prompt", points = 2, content = new { correctAnswer = false } };

    [Fact]
    public async Task RequiresRoleOwnershipAssociationAntiforgeryAndAnExplicitConditionalRequest()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var adminUser = await data.AddAdminAsync();
        using var admin = await data.LoginAsync(adminUser);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var student = await data.LoginAsync(data.Student);
        using var anonymous = api.CreateClient();
        var token = await CsrfAsync(owner);
        var item = await CreateDraft(owner, token, data.MainModule.Id);
        await ExpectAsync(Publication(anonymous, null, item, false), HttpStatusCode.Unauthorized);
        await ExpectAsync(Publication(student, await CsrfAsync(student), item, false), HttpStatusCode.Forbidden);
        await ExpectAsync(Publication(admin, await CsrfAsync(admin), item, false), HttpStatusCode.NotFound);
        await ExpectAsync(Publication(other, await CsrfAsync(other), item, false), HttpStatusCode.NotFound);
        await ExpectAsync(Publication(owner, null, item, false), HttpStatusCode.BadRequest);
        await ExpectAsync(Publication(owner, token, item with { Id = "!" }, false), HttpStatusCode.BadRequest);
        await ExpectAsync(Publication(owner, token, item with { Id = api.Encode(data.FirstActivity.Id) }, false), HttpStatusCode.NotFound);
        await ExpectAsync(Publication(owner, token, item with { Revision = "" }, false), (HttpStatusCode)428);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, Detail(item.Id) + "/set-publish", token,
            new { isPublished = false }), (HttpStatusCode)428);
        await ExpectAsync(Publication(owner, token, item with { Revision = "bad-revision" }, false), HttpStatusCode.BadRequest);
        await ExpectAsync(Publication(owner, token, item with { Revision = "0000000000000001" }, false), HttpStatusCode.PreconditionFailed);
        foreach (var raw in new[] { "{}", """{"isPublished":null}""", """{"isPublished":"false"}""",
                     """{"isPublished":false,"isPublished":true}""", """{"isPublished":false,"extra":true}""" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Detail(item.Id) + "/set-publish");
            request.Headers.Add("X-CSRF-TOKEN", token);
            request.Content = new StringContent(raw, Encoding.UTF8, "application/json");
            await ExpectAsync(owner.SendAsync(request), HttpStatusCode.BadRequest);
        }
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, StudentUrl(item.Id) + "/set-publish", token,
            new { isPublished = true }), HttpStatusCode.NotFound);

        await using var db = await api.OpenDbAsync();
        var activityId = Decode(item.Id);
        var subtype = db.Assessments.Where(a => a.ActivityId == activityId);
        await subtype.ExecuteUpdateAsync(set => set.SetProperty(a => a.IsDeleted, true));
        await ExpectAsync(Publication(owner, token, item, false), HttpStatusCode.NotFound);
        await db.Assessments.IgnoreQueryFilters().Where(a => a.ActivityId == activityId)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.IsDeleted, false));
        db.Lessons.Add(new Lesson { ActivityId = activityId, ContentMarkdown = "Conflicting subtype fixture" });
        await db.SaveChangesAsync();
        await ExpectAsync(Publication(owner, token, item, false), HttpStatusCode.NotFound);
        await db.Lessons.Where(l => l.ActivityId == activityId).ExecuteDeleteAsync();
        await db.CourseModules.Where(m => m.Id == data.MainModule.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.IsDeleted, true));
        await ExpectAsync(Publication(owner, token, item, false), HttpStatusCode.NotFound);
        await db.CourseModules.IgnoreQueryFilters().Where(m => m.Id == data.MainModule.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.IsDeleted, false));
        await db.Courses.Where(c => c.Id == data.Course.Id).ExecuteUpdateAsync(set => set.SetProperty(c => c.IsDeleted, true));
        await ExpectAsync(Publication(owner, token, item, false), HttpStatusCode.NotFound);
        await db.Courses.IgnoreQueryFilters().Where(c => c.Id == data.Course.Id).ExecuteUpdateAsync(set => set
            .SetProperty(c => c.IsDeleted, false).SetProperty(c => c.InstructorId, adminUser.Id));
        Assert.Equal(item, await ChangePublication(admin, await CsrfAsync(admin), item, false));
    }

    [Fact]
    public async Task PersistsOnlyTransitionsAndSharesTheRevisionWithSettingsAndQuestions()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var draft = await CreateDraft(owner, token, data.DraftModule.Id);
        await using var db = await api.OpenDbAsync();
        var activityId = Decode(draft.Id);
        var activity = db.CourseActivities.AsNoTracking().Where(a => a.Id == activityId);
        var fingerprint = await activity.Select(a => a.CreationFingerprint).SingleAsync();
        Assert.NotNull(fingerprint);

        Assert.Equal(draft, await ChangePublication(owner, token, draft, false));
        await AssertIssue(Publication(owner, token, draft, true), HttpStatusCode.BadRequest, "assessment.no_questions");
        Assert.Equal(draft, (await Snapshot(owner, draft.Id)).Settings);
        var authored = await WriteQuestion(owner, token, draft, FalseQuestion);
        await ExpectAsync(Publication(owner, token, draft, true), HttpStatusCode.PreconditionFailed);
        var edited = await ReadAsync<ManagedAssessmentResponse>(Edit(owner, token, draft.Id, new { title = "Edited title" }, authored.Revision));
        await ExpectAsync(Publication(owner, token, draft with { Revision = authored.Revision }, true), HttpStatusCode.PreconditionFailed);
        var published = await ChangePublication(owner, token, edited, true);
        Assert.Equal(edited with { IsPublished = true, Revision = published.Revision }, published);
        Assert.True(string.CompareOrdinal(published.Revision, edited.Revision) > 0);
        Assert.Equal(published, await ChangePublication(owner, token, published, true));
        await ExpectAsync(Publication(owner, token, edited, true), HttpStatusCode.PreconditionFailed);
        await ExpectAsync(Edit(owner, token, draft.Id, new { title = "Stale" }, edited.Revision), HttpStatusCode.PreconditionFailed);
        await ExpectAsync(QuestionRequest(owner, token, edited, FalseQuestion), HttpStatusCode.PreconditionFailed);
        await AssertIssue(QuestionRequest(owner, token, published, FalseQuestion), HttpStatusCode.Conflict, "assessment_question.published");

        var unpublished = await ChangePublication(owner, token, published, false);
        Assert.Empty((await Snapshot(owner, draft.Id)).ReadOnlyReasons);
        await ExpectAsync(Publication(owner, token, edited, true), HttpStatusCode.PreconditionFailed);
        await ExpectAsync(Publication(owner, token, published, false), HttpStatusCode.PreconditionFailed);
        Assert.Equal(unpublished, await ChangePublication(owner, token, unpublished, false));
        var write = await WriteQuestion(owner, token, unpublished, FalseQuestion);
        var republished = await ChangePublication(owner, token, unpublished with { Revision = write.Revision }, true);
        var row = await activity.SingleAsync();
        Assert.True(row.IsPublished);
        Assert.Equal(republished.Revision, AssessmentManagementService.RevisionOf(row));
        Assert.Equal(draft.CreationOperationId, row.CreationOperationId);
        Assert.Equal(fingerprint, row.CreationFingerprint);
        Assert.Equal(new[] { authored.QuestionId, write.QuestionId }, (await Snapshot(owner, draft.Id)).Questions.Select(q => q.Id));

        var lastTimestamp = DateTime.SpecifyKind(DateTime.MaxValue.AddTicks(-9), DateTimeKind.Utc);
        await activity.ExecuteUpdateAsync(set => set.SetProperty(a => a.UpdatedAt, lastTimestamp));
        var last = republished with { Revision = AssessmentManagementService.RevisionOf(lastTimestamp) };
        await AssertIssue(Publication(owner, token, last, false), HttpStatusCode.Conflict, "assessment.publication_revision_exhausted");
        Assert.Equal(last, (await Snapshot(owner, draft.Id)).Settings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidLegacySetLeavesContentSettingsAndPublicationStateUntouched(bool alreadyPublished)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var item = await CreateDraft(owner, token, data.MainModule.Id);
        await using var db = await api.OpenDbAsync();
        var activityId = Decode(item.Id);
        var assessment = await db.Assessments.SingleAsync(a => a.ActivityId == activityId);
        var key = JsonDocument.Parse("""{"acceptedAnswers":["valid","private\r\nkey"]}""");
        db.AssessmentQuestions.Add(new AssessmentQuestion
        {
            AssessmentId = assessment.Id, OrderIndex = 1, Text = "Legacy question", Points = 1,
            QuestionType = QuestionType.ShortAnswer, QuestionData = key
        });
        assessment.MaxAttempts = 150;
        assessment.TimeLimitMinutes = 0;
        await db.SaveChangesAsync();
        await db.CourseActivities.Where(a => a.Id == activityId)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.IsPublished, alreadyPublished));
        var before = await Snapshot(owner, item.Id);
        Assert.Equal("assessment.invalid_publication_short_answer", before.PublicationIssue?.Code);
        using var response = await Publication(owner, token, before.Settings, true);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Question 1", body);
        Assert.DoesNotContain("private", body);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await Snapshot(owner, item.Id)));
        var unpublished = await ChangePublication(owner, token, before.Settings, false);
        Assert.Equal(alreadyPublished, unpublished.Revision != before.Settings.Revision);
        Assert.False(unpublished.IsPublished);
    }

    [Fact]
    public async Task GroupedPublicationUsesEffectiveWeightsAndRejectsMixedAndRetainedOnlyGroups()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await CsrfAsync(owner);
        var item = await CreateDraft(owner, token, data.MainModule.Id);
        await using var db = await api.OpenDbAsync();
        var assessment = await db.Assessments.SingleAsync(a => a.ActivityId == Decode(item.Id));
        assessment.TimeLimitMinutes = 0;
        assessment.MaxAttempts = 151;
        var group = new AssessmentQuestionGroup { AssessmentId = assessment.Id, DrawCount = 1, PointsPerQuestion = 3.25m };
        var first = new AssessmentQuestion { AssessmentId = assessment.Id, OrderIndex = 1, Points = -1, Text = "Grouped False",
            QuestionType = QuestionType.TrueFalse, QuestionData = JsonDocument.Parse("""{"correctAnswer":false}"""), Group = group };
        var second = new AssessmentQuestion { AssessmentId = assessment.Id, OrderIndex = 2, Points = 0, Text = "Grouped short text",
            QuestionType = QuestionType.ShortAnswer, QuestionData = JsonDocument.Parse("""{"acceptedAnswers":["\r\ncompatible\n"]}""") };
        db.AssessmentQuestions.AddRange(first, second);
        await db.SaveChangesAsync();
        await AssertIssue(Publication(owner, token, item, true), HttpStatusCode.BadRequest, "assessment.invalid_groups");
        second.Group = group;
        group.IsDeleted = true;
        await db.SaveChangesAsync();
        await AssertIssue(Publication(owner, token, item, true), HttpStatusCode.BadRequest, "assessment.invalid_groups");
        group.IsDeleted = false;
        await db.SaveChangesAsync();
        var published = await ChangePublication(owner, token, item, true);
        var started = await ReadAsync<AssessmentAttemptResponse>(Start(student, await CsrfAsync(student), item.Id));
        Assert.Null(started.ExpiresAt);
        var snapshot = await Snapshot(owner, item.Id);
        Assert.Equal(new[] { "attemptHistory", "published" }, snapshot.ReadOnlyReasons);
        Assert.True(snapshot.IsGrouped);
        Assert.Equal(3.25m, snapshot.AvailablePoints);
        var captured = await db.AttemptQuestions.SingleAsync(q => q.Attempt.AssessmentId == assessment.Id);
        Assert.Contains(captured.AssessmentQuestionId, new[] { first.Id, second.Id });
        Assert.Equal(3.25m, captured.Points);
        var unpublished = await ChangePublication(owner, token, published, false);
        Assert.True((await ChangePublication(owner, token, unpublished, true)).IsPublished);
    }

    [Fact]
    public async Task WaitingPublicationCannotValidateAnObsoleteQuestionSet()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var item = await CreateDraft(owner, token, data.MainModule.Id);
        var id = Decode(item.Id);
        await using var db = await api.OpenDbAsync();
        await using var rowLock = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM course_activities WHERE id = {id} FOR UPDATE");
        var write = WriteQuestion(owner, token, item, FalseQuestion);
        Task<HttpResponseMessage>? publish = null;
        try
        {
            await Observe(id, "ExclusiveLock", true);
            publish = Publication(owner, token, item, true);
            await Observe(id, "ExclusiveLock", false);
            Assert.False(publish.IsCompleted);
        }
        finally
        {
            await rowLock.RollbackAsync();
            await write.WaitAsync(Wait);
            if (publish is not null)
                await ExpectAsync(publish.WaitAsync(Wait), HttpStatusCode.PreconditionFailed);
        }
        var saved = await Snapshot(owner, item.Id);
        Assert.False(saved.Settings.IsPublished);
        Assert.Single(saved.Questions);
        Assert.True((await ChangePublication(owner, token, saved.Settings, true)).IsPublished);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublicationCommitsBeforeWaitingStartAndQuestionWriter(bool publish)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await CsrfAsync(owner);
        var studentToken = await CsrfAsync(student);
        var item = await CreateDraft(owner, token, data.MainModule.Id);
        var id = Decode(item.Id);
        var authored = await WriteQuestion(owner, token, item, FalseQuestion);
        item = item with { Revision = authored.Revision };
        if (!publish)
            item = await ChangePublication(owner, token, item, true);
        await using var db = await api.OpenDbAsync();
        await using var rowLock = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM course_activities WHERE id = {id} FOR UPDATE");
        var transition = ChangePublication(owner, token, item, publish);
        Task<HttpResponseMessage>? start = null;
        Task<HttpResponseMessage>? write = null;
        try
        {
            await Observe(id, "ExclusiveLock", true);
            start = Start(student, studentToken, item.Id);
            await Observe(id, "ShareLock", false);
            write = QuestionRequest(owner, token, item, FalseQuestion);
            await Observe(id, "ExclusiveLock", false);
            Assert.False(start.IsCompleted);
            Assert.False(write.IsCompleted);
        }
        finally
        {
            await rowLock.RollbackAsync();
            await transition.WaitAsync(Wait);
            if (start is not null)
                await ExpectAsync(start.WaitAsync(Wait), publish ? HttpStatusCode.OK : HttpStatusCode.NotFound);
            if (write is not null)
                await ExpectAsync(write.WaitAsync(Wait), HttpStatusCode.PreconditionFailed);
        }
        if (publish)
            await AssertIssue(QuestionRequest(owner, token, await transition, FalseQuestion), HttpStatusCode.Conflict, "assessment_question.published");
        Assert.Equal(publish, await db.AssessmentAttempts.AnyAsync(a => a.Assessment.ActivityId == id));
    }

    [Fact]
    public async Task StartCommittingFirstPermanentlyFreezesAnUnpublishedAssessment()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await CsrfAsync(owner);
        var studentToken = await CsrfAsync(student);
        var item = await CreateDraft(owner, token, data.MainModule.Id);
        var authored = await WriteQuestion(owner, token, item, FalseQuestion);
        var published = await ChangePublication(owner, token, item with { Revision = authored.Revision }, true);
        var id = Decode(item.Id);
        await using var db = await api.OpenDbAsync();
        await using var tableLock = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE assessment_attempts IN SHARE MODE");
        var start = ReadAsync<AssessmentAttemptResponse>(Start(student, studentToken, item.Id));
        Task<ManagedAssessmentResponse>? transition = null;
        try
        {
            await Observe(id, "ShareLock", true);
            transition = ChangePublication(owner, token, published, false);
            await Observe(id, "ExclusiveLock", false);
            Assert.False(transition.IsCompleted);
        }
        finally
        {
            await tableLock.RollbackAsync();
            await start.WaitAsync(Wait);
            if (transition is not null)
                await transition.WaitAsync(Wait);
        }
        var unpublished = await transition!;
        var attempt = await start;
        Assert.False(unpublished.IsPublished);
        Assert.Equal(new[] { "attemptHistory" }, (await Snapshot(owner, item.Id)).ReadOnlyReasons);
        await AssertIssue(QuestionRequest(owner, token, unpublished, FalseQuestion), HttpStatusCode.Conflict, "assessment_question.attempt_history");
        var history = db.AssessmentAttempts.Where(a => a.Id == Decode(attempt.AssessmentAttemptSqid));
        await history.ExecuteUpdateAsync(set => set.SetProperty(a => a.IsDeleted, true));
        Assert.Equal(new[] { "attemptHistory" }, (await Snapshot(owner, item.Id)).ReadOnlyReasons);
        Assert.True((await ChangePublication(owner, token, unpublished, true)).IsPublished);
    }

    private long Decode(string id) => Assert.Single(api.Sqids.Decode(id));
    private Task Observe(long id, string mode, bool granted) =>
        AssessmentQuestionManagementTests.ObserveLockAsync(api, id, mode, granted);

    private Task<ManagedAssessmentResponse> CreateDraft(HttpClient owner, string token, long moduleId) =>
        ReadAsync<ManagedAssessmentResponse>(JsonAsync(owner, HttpMethod.Post,
            $"/api/module/instructor/{api.Encode(moduleId)}/assessments", token,
            new { title = "Publication fixture", timeLimitMinutes = 10, maxAttempts = 3, showResults = true, creationOperationId = Guid.NewGuid() }));

    private static Task<HttpResponseMessage> Publication(HttpClient owner, string? token, ManagedAssessmentResponse item, bool state) =>
        JsonAsync(owner, HttpMethod.Post, Detail(item.Id) + "/set-publish", token, new { isPublished = state, expectedRevision = item.Revision });

    private static Task<ManagedAssessmentResponse> ChangePublication(HttpClient owner, string token, ManagedAssessmentResponse item, bool state) =>
        ReadAsync<ManagedAssessmentResponse>(Publication(owner, token, item, state));

    private static Task<AssessmentQuestionManagementResponse> Snapshot(HttpClient owner, string id) =>
        ReadAsync<AssessmentQuestionManagementResponse>(owner.GetAsync(Detail(id) + "/questions"));

    private static async Task<HttpResponseMessage> QuestionRequest(HttpClient owner, string token, ManagedAssessmentResponse item, object question)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Detail(item.Id) + "/questions");
        request.Content = JsonContent.Create(question);
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("X-Assessment-Revision", item.Revision);
        return await owner.SendAsync(request);
    }

    private static Task<AssessmentQuestionMutationResponse> WriteQuestion(HttpClient owner, string token, ManagedAssessmentResponse item, object question) =>
        ReadAsync<AssessmentQuestionMutationResponse>(QuestionRequest(owner, token, item, question));

    private static async Task AssertIssue(Task<HttpResponseMessage> request, HttpStatusCode status, string code)
    {
        using var response = await request;
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<Error>())?.Code);
    }
}
