using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Api.Services.Content;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Backend.Api.Tests.Core.AssessmentQuestionAuthoringTests;
using static Backend.Api.Tests.Integration.InstructorAssessmentManagementTests;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class AssessmentQuestionManagementTests(WorkspaceApiFactory api)
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public async Task EmbeddedShortTextLineBreaksCannotCreateOrEditQuestions(string lineBreak)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await DraftAsync(data);
        var path = Path(api.Encode(fixture.ActivityId));
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var before = await Snapshot(owner, path);
        var saved = await ReadAsync<AssessmentQuestionMutationResponse>(
            Send(owner, HttpMethod.Post, path, token, before.Settings.Revision, Request("ShortAnswer", Short)));
        var authored = Assert.Single((await Snapshot(owner, path)).Questions);

        var invalid = Request("ShortAnswer", JsonSerializer.Serialize(
            new { acceptedAnswers = new[] { $"Alpha{lineBreak}Beta" }, isCaseSensitive = true }));
        foreach (var (method, endpoint) in new[] { (HttpMethod.Post, path), (HttpMethod.Put, path + "/" + saved.QuestionId) })
        {
            using var error = await Send(owner, method, endpoint, token, saved.Revision, invalid);
            Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
            Assert.Equal("assessment_question.invalid_content", (await error.Content.ReadFromJsonAsync<Error>())!.Code);
            Assert.DoesNotContain("Alpha", await error.Content.ReadAsStringAsync());
            var current = await Snapshot(owner, path);
            Assert.Equal(saved.Revision, current.Settings.Revision);
            Assert.Equal(JsonSerializer.Serialize(authored), JsonSerializer.Serialize(Assert.Single(current.Questions)));
        }

        await using var db = await api.OpenDbAsync();
        Assert.Single(await db.AssessmentQuestions.IgnoreQueryFilters().Where(q => q.AssessmentId == fixture.Id).ToListAsync());
    }

    [Fact]
    public async Task PersistsAllTypesSwapsGappedOrdersSoftRemovesAndHidesKeysFromStudents()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await DraftAsync(data);
        var id = api.Encode(fixture.ActivityId);
        var path = Path(id);
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await CsrfAsync(owner);
        var empty = await Snapshot(owner, path);
        Assert.Equal(0, empty.LiveQuestionCount);
        Assert.Equal(0, empty.ParticipationQuestionCount);
        Assert.Equal(0m, empty.AvailablePoints);
        var revision = empty.Settings.Revision;
        var ids = new List<string>();
        foreach (var (type, content) in new[] { ("MultipleChoice", Choice), ("MultipleSelect", Select), ("ShortAnswer", Short), ("TrueFalse", FalseKey) })
        {
            var saved = await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Post, path, token, revision, Request(type, content)));
            Assert.True(string.CompareOrdinal(saved.Revision, revision) > 0);
            revision = saved.Revision;
            ids.Add(saved.QuestionId);
        }

        using var get = await owner.GetAsync(path);
        Assert.True(get.Headers.CacheControl?.Private);
        Assert.True(get.Headers.CacheControl?.NoStore);
        var snapshot = await get.Content.ReadFromJsonAsync<AssessmentQuestionManagementResponse>();
        Assert.NotNull(snapshot);
        Assert.Equal(revision, snapshot.Settings.Revision);
        Assert.Equal(ids, snapshot.Questions.Select(q => q.Id));
        Assert.Equal(4, snapshot.LiveQuestionCount);
        Assert.Equal(4, snapshot.ParticipationQuestionCount);
        Assert.Equal(9m, snapshot.AvailablePoints);
        Assert.False(snapshot.Questions.Last().Content!.Value.GetProperty("correctAnswer").GetBoolean());
        var options = snapshot.Questions[0].Content!.Value.GetProperty("options");
        var firstOptionId = options[0].GetProperty("id").GetString();
        var updated = await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Put, path + "/" + ids[0], token, revision,
            new { type = "MultipleChoice", prompt = "Edited", points = 3.25m, content = new { options = new[]
            {
                new { id = firstOptionId, text = "Retained", isCorrect = true },
                new { id = options[1].GetProperty("id").GetString(), text = "Other", isCorrect = false }
            } } }));
        Assert.Equal(ids[0], updated.QuestionId);

        var removed = await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Delete, path + "/" + ids[1], token, updated.Revision));
        var swapped = await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Post, path + "/reorder", token, removed.Revision,
            new { questionId = ids[2], neighborId = ids[0] }));
        var final = await Snapshot(owner, path);
        Assert.Equal(swapped.Revision, final.Settings.Revision);
        Assert.Equal(new[] { ids[2], ids[0], ids[3] }, final.Questions.Select(q => q.Id));
        Assert.Equal(new[] { 0, 2, 3 }, final.Questions.Select(q => q.OrderIndex));
        Assert.Equal(firstOptionId, final.Questions[1].Content!.Value.GetProperty("options")[0].GetProperty("id").GetString());
        await using var db = await api.OpenDbAsync();
        var hidden = await db.AssessmentQuestions.IgnoreQueryFilters().SingleAsync(q => q.AssessmentId == fixture.Id && q.IsDeleted);
        Assert.Equal(ids[1], api.Encode(hidden.Id));
        Assert.NotNull(hidden.DeletedAt);
        Assert.Equal(1, hidden.OrderIndex);

        await ChangePublicationAsync(fixture, published: true);
        var attempt = await ReadAsync<AssessmentAttemptResponse>(Start(student, await CsrfAsync(student), id));
        var studentUrl = StudentUrl(id) + "/attempt/" + attempt.AssessmentAttemptSqid;
        var detail = await ReadAsync<JsonElement>(student.GetAsync(studentUrl));
        var rows = detail.GetProperty("questions").EnumerateArray().ToArray();
        Assert.Equal(new[] { "ShortAnswer", "MultipleChoice", "TrueFalse" }, rows.Select(q => q.GetProperty("questionType").GetString()));
        Assert.Equal(new[] { 2.25m, 3.25m, 2.25m }, rows.Select(q => q.GetProperty("points").GetDecimal()));
        foreach (var field in new[] { "isCorrect", "correctAnswer", "acceptedAnswers" })
            Assert.DoesNotContain(field, detail.GetRawText());
        var captured = await db.AttemptQuestions.Where(q => q.Attempt.AssessmentId == fixture.Id).OrderBy(q => q.OrderIndex).ToListAsync();
        Assert.Equal(final.Questions.Select(q => q.Id), captured.Select(q => api.Encode(q.AssessmentQuestionId)));
    }

    [Fact]
    public async Task RequiresOwnershipRoleLiveAssociationsAntiforgeryRevisionAndBoundedStrictJson()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var a = await DraftAsync(data);
        var b = await DraftAsync(data, 32);
        var path = Path(api.Encode(a.ActivityId));
        var otherPath = Path(api.Encode(b.ActivityId));
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var unrelated = await data.LoginAsync(data.OtherInstructor);
        using var admin = await data.LoginAsync(await data.AddAdminAsync());
        using var anonymous = api.CreateClient();
        var revision = (await Snapshot(owner, path)).Settings.Revision;
        var request = Request("TrueFalse", FalseKey);
        foreach (var (client, status) in new[]
                 {
                     (anonymous, HttpStatusCode.Unauthorized), (student, HttpStatusCode.Forbidden),
                     (unrelated, HttpStatusCode.NotFound), (admin, HttpStatusCode.NotFound)
                 })
        {
            await ExpectAsync(client.GetAsync(path), status);
            var csrf = status == HttpStatusCode.NotFound ? await CsrfAsync(client) : null;
            await ExpectAsync(Send(client, HttpMethod.Post, path, csrf, revision, request), status);
        }

        var token = await CsrfAsync(owner);
        await ExpectAsync(owner.GetAsync(Path(api.Encode(a.Id))), HttpStatusCode.NotFound);
        await ExpectAsync(owner.GetAsync(Path(api.Encode(data.FirstActivity.Id))), HttpStatusCode.NotFound);
        await ExpectAsync(Send(owner, HttpMethod.Post, path, null, revision, request), HttpStatusCode.BadRequest);
        await ExpectAsync(Send(owner, HttpMethod.Post, path, token, null, request), (HttpStatusCode)428);
        await ExpectAsync(Send(owner, HttpMethod.Post, path, token, "invalid", request), HttpStatusCode.BadRequest);
        foreach (var json in new[]
                 {
                     """{"type":"TrueFalse","Type":"TrueFalse","prompt":"A","points":1,"content":{"correctAnswer":false}}""",
                     """{"type":"TrueFalse","prompt":"\ud800","points":1,"content":{"correctAnswer":false}}""",
                     """{"type":"TrueFalse","prompt":"A","points":1,"content":{"correctAnswer":false},"bankId":"X"}"""
                 })
            await ExpectAsync(Send(owner, HttpMethod.Post, path, token, revision, new StringContent(json, Encoding.UTF8, "application/json")),
                HttpStatusCode.BadRequest);
        var oversized = new string('x', AssessmentQuestionAuthoring.MaxRequestBytes + 1);
        await ExpectAsync(Send(owner, HttpMethod.Post, path, token, revision, new StringContent(oversized, Encoding.UTF8, "application/json")),
            HttpStatusCode.RequestEntityTooLarge);
        using var streamed = new StreamingJson(oversized);
        streamed.Headers.ContentType = new("application/json");
        await ExpectAsync(Send(owner, HttpMethod.Post, path, token, revision, streamed), HttpStatusCode.RequestEntityTooLarge);
        using var preflight = new HttpRequestMessage(HttpMethod.Options, path);
        preflight.Headers.Add("Origin", "http://localhost:5173");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "x-assessment-revision,x-csrf-token,authorization,content-type");
        using var cors = await owner.SendAsync(preflight);
        Assert.Equal(HttpStatusCode.NoContent, cors.StatusCode);
        Assert.Contains("x-assessment-revision", string.Join(",", cors.Headers.GetValues("Access-Control-Allow-Headers")), StringComparison.OrdinalIgnoreCase);

        var other = await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Post, otherPath, token,
            (await Snapshot(owner, otherPath)).Settings.Revision, request));
        await ExpectAsync(Send(owner, HttpMethod.Put, path + "/" + other.QuestionId, token, revision, request), HttpStatusCode.NotFound);
        await ExpectAsync(Send(owner, HttpMethod.Delete, path + "/" + other.QuestionId, token, revision), HttpStatusCode.NotFound);
        await ExpectAsync(Send(owner, HttpMethod.Post, path + "/reorder", token, revision, new { questionId = other.QuestionId, neighborId = other.QuestionId }),
            HttpStatusCode.NotFound);
        Assert.Empty((await Snapshot(owner, path)).Questions);
        Assert.Single((await Snapshot(owner, otherPath)).Questions);
    }

    [Fact]
    public async Task ConditionalReplayAndEveryStaleMutationPreserveConcurrentSettingsAndQuestions()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await DraftAsync(data);
        var id = api.Encode(fixture.ActivityId);
        var path = Path(id);
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var initial = await Snapshot(owner, path);
        var request = Request("TrueFalse", FalseKey);
        var parallel = await Task.WhenAll(
            Send(owner, HttpMethod.Post, path, token, initial.Settings.Revision, request),
            Send(owner, HttpMethod.Post, path, token, initial.Settings.Revision, request));
        using var accepted = Assert.Single(parallel, item => item.StatusCode == HttpStatusCode.OK);
        using var rejected = Assert.Single(parallel, item => item.StatusCode == HttpStatusCode.PreconditionFailed);
        var append = await accepted.Content.ReadFromJsonAsync<AssessmentQuestionMutationResponse>();
        Assert.NotNull(append);
        var current = await Snapshot(owner, path);
        Assert.Single(current.Questions);
        Assert.Equal(append.Revision, current.Settings.Revision);
        await ExpectAsync(Edit(owner, token, id, new { title = "Stale settings" }, initial.Settings.Revision), HttpStatusCode.PreconditionFailed);
        var settings = await ReadAsync<ManagedAssessmentResponse>(Edit(owner, token, id, new { title = "Concurrent title" }, append.Revision));
        foreach (var (method, suffix, body) in Mutations(append.QuestionId, append.QuestionId, request))
            await ExpectAsync(Send(owner, method, path + suffix, token, append.Revision, body), HttpStatusCode.PreconditionFailed);
        var after = await Snapshot(owner, path);
        Assert.Equal("Concurrent title", after.Settings.Title);
        Assert.Equal(settings.Revision, after.Settings.Revision);
        Assert.Equal(append.QuestionId, Assert.Single(after.Questions).Id);
        await using var db = await api.OpenDbAsync();
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Theory]
    [InlineData(AssessmentAttemptStatus.InProgress, false)]
    [InlineData(AssessmentAttemptStatus.Submitted, false)]
    [InlineData(AssessmentAttemptStatus.Expired, false)]
    [InlineData(AssessmentAttemptStatus.Graded, true)]
    public async Task EveryMutationRemainsFrozenAfterAttemptAndControlledUnpublication(AssessmentAttemptStatus status, bool deleted)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await SeedPublishedAsync(api, data, 30);
        var id = api.Encode(fixture.ActivityId);
        var path = Path(id);
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await CsrfAsync(owner);
        var before = await Snapshot(owner, path);
        Assert.Equal(new[] { "published" }, before.ReadOnlyReasons);
        var question = Assert.Single(before.Questions).Id;
        await AssertFrozen(owner, token, path, before.Settings.Revision, question, "assessment_question.published");

        await ReadAsync<AssessmentAttemptResponse>(Start(student, await CsrfAsync(student), id));
        await using var db = await api.OpenDbAsync();
        var attempt = await db.AssessmentAttempts.SingleAsync(a => a.AssessmentId == fixture.Id);
        attempt.Status = status;
        attempt.IsDeleted = deleted;
        attempt.DeletedAt = deleted ? DateTime.UtcNow : null;
        await db.SaveChangesAsync();
        await ChangePublicationAsync(fixture, published: false);
        var after = await Snapshot(owner, path);
        Assert.Equal(new[] { "attemptHistory" }, after.ReadOnlyReasons);
        await AssertFrozen(owner, token, path, after.Settings.Revision, question, "assessment_question.attempt_history");
        Assert.Equal(after.Settings.Revision, (await Snapshot(owner, path)).Settings.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GroupsIncludingRetainedGroupsReportHonestTotalsAndPermitDraftRepairs(bool deleted)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await DraftAsync(data);
        await using var db = await api.OpenDbAsync();
        var group = new AssessmentQuestionGroup
        {
            AssessmentId = fixture.Id, PointsPerQuestion = 3.5m, DrawCount = 1, IsDeleted = deleted,
            Questions = [new() { AssessmentId = fixture.Id, Text = "Grouped", Points = 1, QuestionType = QuestionType.TrueFalse,
                QuestionData = JsonDocument.Parse(FalseKey) }]
        };
        db.AssessmentQuestionGroups.Add(group);
        await db.SaveChangesAsync();
        var path = Path(api.Encode(fixture.ActivityId));
        using var owner = await data.LoginAsync(data.Owner);
        var snapshot = await Snapshot(owner, path);
        var row = Assert.Single(snapshot.Questions);
        var pool = Assert.Single(snapshot.Groups);
        Assert.Equal(pool.Id, row.GroupId);
        Assert.Equal(1, pool.CandidateCount);
        Assert.Equal(1, snapshot.LiveQuestionCount);
        Assert.Equal(deleted ? null : 1, snapshot.ParticipationQuestionCount);
        Assert.Equal(deleted ? null : 3.5m, snapshot.AvailablePoints);
        Assert.True(snapshot.IsGrouped);
        Assert.Empty(snapshot.ReadOnlyReasons);
        var edit = await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Put,
            path + "/" + row.Id, await CsrfAsync(owner), snapshot.Settings.Revision, Request("TrueFalse", FalseKey, "2")));
        var after = await Snapshot(owner, path);
        Assert.Equal(edit.Revision, after.Settings.Revision);
        Assert.Equal(pool.Id, Assert.Single(after.Questions).GroupId);
        Assert.Equal(deleted ? null : 3.5m, after.AvailablePoints);
    }

    [Fact]
    public async Task LegacyRepairsPreserveBankProvenanceAndCanRemoveInvalidRowsIndividually()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await DraftAsync(data);
        await using var db = await api.OpenDbAsync();
        var (source, copy) = AddBankLinkedCopy(db, data, fixture.Id, QuestionType.TrueFalse, FalseKey, 1);
        db.AssessmentQuestions.AddRange(
            new AssessmentQuestion { AssessmentId = fixture.Id, OrderIndex = 10, Text = new string('a', 4001),
                QuestionType = QuestionType.Coding, QuestionData = JsonDocument.Parse("{}") },
            new AssessmentQuestion { AssessmentId = fixture.Id, OrderIndex = 20, Text = "Malformed",
                QuestionType = QuestionType.TrueFalse, QuestionData = JsonDocument.Parse("{}") });
        await db.SaveChangesAsync();

        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var path = Path(api.Encode(fixture.ActivityId));
        var view = await Snapshot(owner, path);
        Assert.Equal(3, view.LiveQuestionCount);
        Assert.Null(view.AvailablePoints);
        Assert.Null(view.Questions[1].Content);
        Assert.Null(view.Questions[2].Content);
        Assert.True(view.Questions[0].BankLinked);
        await ExpectAsync(Send(owner, HttpMethod.Put, path + "/" + api.Encode(copy.Id), token, view.Settings.Revision,
            Request("TrueFalse", FalseKey)), HttpStatusCode.BadRequest);

        var first = await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Delete, path + "/" + view.Questions[1].Id,
            token, view.Settings.Revision));
        var second = await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Delete, path + "/" + view.Questions[2].Id,
            token, first.Revision));
        var fixedCopy = await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Put, path + "/" + api.Encode(copy.Id),
            token, second.Revision, Request("TrueFalse", """{"correctAnswer":true}""", "2")));
        var after = await Snapshot(owner, path);
        Assert.Equal(fixedCopy.Revision, after.Settings.Revision);
        Assert.Equal(2m, after.AvailablePoints);
        Assert.Equal(5, Assert.Single(after.Questions).OrderIndex);
        Assert.Equal(source.Id, await db.AssessmentQuestions.Where(q => q.Id == copy.Id).Select(q => q.QuestionId).SingleAsync());
        var untouched = await db.Questions.AsNoTracking().SingleAsync(q => q.Id == source.Id);
        Assert.Equal("Source prompt", untouched.Text);
        Assert.False(untouched.QuestionData.RootElement.GetProperty("correctAnswer").GetBoolean());
    }

    internal static (Question Source, AssessmentQuestion Copy) AddBankLinkedCopy(AppDbContext db, WorkspaceData data,
        long assessmentId, QuestionType type, string key, decimal points)
    {
        db.Entry(data.Owner).State = EntityState.Unchanged;
        var bank = new QuestionBank { CourseId = data.Course.Id, OwnerId = data.Owner.Id, User = data.Owner, Name = "Fixture bank" };
        var source = new Question
        {
            QuestionBank = bank, Text = "Source prompt", QuestionType = type, QuestionData = JsonDocument.Parse(key)
        };
        var copy = new AssessmentQuestion
        {
            AssessmentId = assessmentId, OrderIndex = 5, Text = "Snapshot", QuestionType = type,
            QuestionData = JsonDocument.Parse(key), Question = source, Points = points
        };
        db.AssessmentQuestions.Add(copy);
        return (source, copy);
    }

    [Fact]
    public async Task OrderStagingFailureRollsBackRowsAndRevisionAndReleasesLock()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await DraftAsync(data);
        var path = Path(api.Encode(fixture.ActivityId));
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var snapshot = await Snapshot(owner, path);
        for (var index = 0; index < 2; index++)
        {
            await ReadAsync<AssessmentQuestionMutationResponse>(Send(owner, HttpMethod.Post, path, token, snapshot.Settings.Revision, Request("TrueFalse", FalseKey)));
            snapshot = await Snapshot(owner, path);
        }
        var swap = new { questionId = snapshot.Questions[0].Id, neighborId = snapshot.Questions[1].Id };
        var failure = new FailSecondOrderUpdate();
        await using var host = api.WithCommandInterceptor(failure);
        using var monitored = await api.LoginAsync(data.Owner.Email, WorkspaceData.Password,
            host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") }));
        await ExpectAsync(Send(monitored, HttpMethod.Post, path + "/reorder", await CsrfAsync(monitored), snapshot.Settings.Revision, swap),
            HttpStatusCode.InternalServerError);
        Assert.Equal(2, failure.Updates);
        var after = await Snapshot(owner, path);
        Assert.Equal(snapshot.Settings.Revision, after.Settings.Revision);
        Assert.Equal(snapshot.Questions.Select(q => (q.Id, q.OrderIndex)), after.Questions.Select(q => (q.Id, q.OrderIndex)));
        await ExpectAsync(Send(owner, HttpMethod.Post, path + "/reorder", token, snapshot.Settings.Revision, swap), HttpStatusCode.OK);
    }

    [Fact]
    public async Task WriterHoldsExclusiveLockThroughCommitAndStudentWaitsBeforeDraftDenial()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await DraftAsync(data);
        var id = api.Encode(fixture.ActivityId);
        var path = Path(id);
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await CsrfAsync(owner);
        var studentToken = await CsrfAsync(student);
        var revision = (await Snapshot(owner, path)).Settings.Revision;
        await using var blocker = await api.OpenDbAsync();
        await using var tx = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM course_activities WHERE id = {fixture.ActivityId} FOR UPDATE");
        var write = Send(owner, HttpMethod.Post, path, token, revision, Request("TrueFalse", FalseKey));
        Task<HttpResponseMessage>? start = null;
        try
        {
            await ObserveLockAsync(fixture.ActivityId, "ExclusiveLock", granted: true);
            start = Start(student, studentToken, id);
            await ObserveLockAsync(fixture.ActivityId, "ShareLock", granted: false);
            Assert.False(start.IsCompleted);
            Assert.Empty((await Snapshot(owner, path)).Questions);
        }
        finally
        {
            await tx.RollbackAsync();
            await ExpectAsync(write.WaitAsync(TimeSpan.FromSeconds(12)), HttpStatusCode.OK);
            if (start is not null)
                await ExpectAsync(start.WaitAsync(TimeSpan.FromSeconds(12)), HttpStatusCode.NotFound);
        }
        var saved = Assert.Single((await Snapshot(owner, path)).Questions);
        await ChangePublicationAsync(fixture, published: true);
        await ReadAsync<AssessmentAttemptResponse>(Start(student, studentToken, id));
        var captured = await blocker.AttemptQuestions.SingleAsync(q => q.Attempt.AssessmentId == fixture.Id);
        Assert.Equal(saved.Id, api.Encode(captured.AssessmentQuestionId));
        Assert.Equal(saved.Points, captured.Points);
        Assert.Equal(saved.OrderIndex, captured.OrderIndex);
    }

    [Fact]
    public async Task StartHoldsSharedLockWhileWriterWaitsAndFrozenStateIsReadAfterRelease()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await SeedPublishedAsync(api, data, 30);
        var id = api.Encode(fixture.ActivityId);
        var path = Path(id);
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var token = await CsrfAsync(owner);
        var studentToken = await CsrfAsync(student);
        var before = await Snapshot(owner, path);
        await using var blocker = await api.OpenDbAsync();
        await using var tx = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlRawAsync("LOCK TABLE assessment_attempts IN SHARE MODE");
        var start = Start(student, studentToken, id);
        Task<HttpResponseMessage>? write = null;
        try
        {
            await ObserveLockAsync(fixture.ActivityId, "ShareLock", granted: true);
            write = Send(owner, HttpMethod.Post, path, token, before.Settings.Revision, Request("TrueFalse", FalseKey));
            await ObserveLockAsync(fixture.ActivityId, "ExclusiveLock", granted: false);
            Assert.False(write.IsCompleted);
        }
        finally
        {
            await tx.RollbackAsync();
            await ExpectAsync(start.WaitAsync(TimeSpan.FromSeconds(12)), HttpStatusCode.OK);
            if (write is not null)
            {
                using var denied = await write.WaitAsync(TimeSpan.FromSeconds(12));
                Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
                Assert.Equal("assessment_question.published", (await denied.Content.ReadFromJsonAsync<Error>())!.Code);
            }
        }
        await ChangePublicationAsync(fixture, published: false);
        var frozen = await Snapshot(owner, path);
        await AssertFrozen(owner, token, path, frozen.Settings.Revision, Assert.Single(frozen.Questions).Id,
            "assessment_question.attempt_history");
    }

    [Fact]
    public async Task WaitingWriterObservesNewHistoryOnUnpublishedFixtureWithUnchangedRevision()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        var fixture = await DraftAsync(data);
        var path = Path(api.Encode(fixture.ActivityId));
        using var owner = await data.LoginAsync(data.Owner);
        var token = await CsrfAsync(owner);
        var empty = await Snapshot(owner, path);
        await ReadAsync<AssessmentQuestionMutationResponse>(
            Send(owner, HttpMethod.Post, path, token, empty.Settings.Revision, Request("TrueFalse", FalseKey)));
        var before = await Snapshot(owner, path);
        Assert.False(before.Settings.IsPublished);
        Assert.Empty(before.ReadOnlyReasons);

        // A fixture transaction supplies attempt history. A real student start would deny this unpublished activity.
        await using var fixtureDb = await api.OpenDbAsync();
        await using var tx = await fixtureDb.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await AssessmentSettingsLock.AcquireAsync(fixtureDb, fixture.ActivityId, shared: true, default);
        await ObserveLockAsync(fixture.ActivityId, "ShareLock", granted: true);
        var write = Send(owner, HttpMethod.Post, path, token, before.Settings.Revision, Request("TrueFalse", FalseKey));
        var committed = false;
        try
        {
            await ObserveLockAsync(fixture.ActivityId, "ExclusiveLock", granted: false);
            Assert.False(write.IsCompleted);
            fixtureDb.AssessmentAttempts.Add(new AssessmentAttempt
            {
                AssessmentId = fixture.Id, StudentId = data.Student.Id, AttemptNumber = 1,
                Status = AssessmentAttemptStatus.Expired, IsDeleted = true, DeletedAt = DateTime.UtcNow
            });
            await fixtureDb.SaveChangesAsync();
            await tx.CommitAsync();
            committed = true;
        }
        finally
        {
            if (!committed) await tx.RollbackAsync();
            using var denied = await write.WaitAsync(TimeSpan.FromSeconds(12));
            if (committed)
            {
                Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
                Assert.Equal("assessment_question.attempt_history", (await denied.Content.ReadFromJsonAsync<Error>())!.Code);
            }
        }

        var after = await Snapshot(owner, path);
        Assert.False(after.Settings.IsPublished);
        Assert.Equal(new[] { "attemptHistory" }, after.ReadOnlyReasons);
        Assert.Equal(before.Settings.Revision, after.Settings.Revision);
        Assert.Equal(JsonSerializer.Serialize(before.Questions), JsonSerializer.Serialize(after.Questions));
        Assert.Single(await fixtureDb.AssessmentQuestions.IgnoreQueryFilters().Where(q => q.AssessmentId == fixture.Id).ToListAsync());

        await using var probe = await api.OpenDbAsync();
        await using var check = await probe.Database.BeginTransactionAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await AssessmentSettingsLock.AcquireAsync(probe, fixture.ActivityId, shared: false, timeout.Token);
        await check.RollbackAsync();
    }

    private Task ObserveLockAsync(long activityId, string mode, bool granted) =>
        ObserveLockAsync(api, activityId, mode, granted);

    internal static async Task ObserveLockAsync(WorkspaceApiFactory api, long activityId, string mode, bool granted)
    {
        await using var db = await api.OpenDbAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!timeout.IsCancellationRequested)
        {
            var found = await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (
                    SELECT 1 FROM pg_locks
                    WHERE locktype = 'advisory' AND objsubid = 2 AND mode = {mode} AND granted = {granted}
                    AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                    AND ((classid::bigint << 32) | objid::bigint) = {activityId}) AS "Value"
                """).SingleAsync(timeout.Token);
            if (found) return;
            await Task.Delay(30, timeout.Token);
        }
        Assert.Fail($"Expected {mode} for this assessment, granted={granted}.");
    }

    private async Task<Assessment> DraftAsync(WorkspaceData data, int order = 30)
    {
        await using var db = await api.OpenDbAsync();
        var assessment = new Assessment { TimeLimitMinutes = 10, MaxAttempts = 2 };
        var activity = new Backend.Persistence.Entities.Courses.CourseActivity
        {
            ModuleId = data.MainModule.Id, Type = Backend.Persistence.Entities.Courses.ActivityType.Assessment,
            Title = "Questions fixture", OrderIndex = order, Assessment = assessment
        };
        db.CourseActivities.Add(activity);
        await db.SaveChangesAsync();
        return assessment;
    }

    private async Task ChangePublicationAsync(Assessment fixture, bool published)
    {
        await using var db = await api.OpenDbAsync();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await AssessmentSettingsLock.AcquireAsync(db, fixture.ActivityId, shared: false, default);
        var query = db.CourseActivities.Where(a => a.Id == fixture.ActivityId);
        var current = await query.Select(a => a.UpdatedAt).SingleAsync();
        var next = AssessmentManagementService.NextRevisionTime(current)!.Value;
        await query.ExecuteUpdateAsync(set => set.SetProperty(a => a.IsPublished, published).SetProperty(a => a.UpdatedAt, next));
        await tx.CommitAsync();
    }

    private static async Task AssertFrozen(HttpClient owner, string token, string path, string revision, string question, string code)
    {
        foreach (var (method, suffix, body) in Mutations(question, question, Request("TrueFalse", FalseKey)))
        {
            using var response = await Send(owner, method, path + suffix, token, revision, body);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(code, (await response.Content.ReadFromJsonAsync<Error>())!.Code);
        }
    }

    private static (HttpMethod Method, string Suffix, object? Body)[] Mutations(string id, string neighbor, object request) =>
        [(HttpMethod.Post, "", request), (HttpMethod.Put, "/" + id, request), (HttpMethod.Delete, "/" + id, null),
            (HttpMethod.Post, "/reorder", new { questionId = id, neighborId = neighbor })];

    private static string Path(string activityId) => Detail(activityId) + "/questions";
    private static Task<AssessmentQuestionManagementResponse> Snapshot(HttpClient client, string path) =>
        ReadAsync<AssessmentQuestionManagementResponse>(client.GetAsync(path));

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, string? csrf,
        string? revision, object? body = null)
    {
        using var message = new HttpRequestMessage(method, path);
        if (body is not null) message.Content = body as HttpContent ?? JsonContent.Create(body);
        if (csrf is not null) message.Headers.Add("X-CSRF-TOKEN", csrf);
        if (revision is not null) message.Headers.Add("X-Assessment-Revision", revision);
        return await client.SendAsync(message);
    }

    private sealed class StreamingJson(string body) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(body)).AsTask();
    }

    private sealed class FailSecondOrderUpdate : DbCommandInterceptor
    {
        internal int Updates { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE assessment_questions", StringComparison.Ordinal) && ++Updates == 2)
                throw new InvalidOperationException("Controlled failure after the temporary order was staged.");
            return ValueTask.FromResult(result);
        }
    }
}
