using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Api.Services.Assessments;
using Backend.Persistence.Entities.Assessments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Users;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class AssessmentParticipationTests(WorkspaceApiFactory api)
{
    private const string ListUrl = "/api/assessments/";
    private const string ChoiceOne = """{"selectedOptionId":"one"}""";
    private const string ChoiceTwo = """{"selectedOptionId":"two"}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ParticipationPersistsWeightedResultsAndHidesScoresWhenRequired(bool showResults)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, showResults: showResults);
        Assert.NotEqual(assessment.Id, assessment.ActivityId);
        Assert.False(data.Course.EnrollmentOpen);
        var url = Url(assessment.ActivityId);
        using var student = await data.LoginAsync(data.Student);
        var list = (await student.GetFromJsonAsync<AssessmentListResponse[]>(ListUrl))!;
        Assert.Equal(api.Encode(assessment.ActivityId), Assert.Single(list).ActivityInfo.Id);
        var detail = (await student.GetFromJsonAsync<AssessmentResponse>(url))!;
        Assert.Equal(api.Encode(assessment.ActivityId), detail.ActivityInfo.Id);
        Assert.Null(detail.LatestAttemptSqid);
        using (var wrongId = await student.GetAsync(Url(assessment.Id)))
            Assert.Equal(HttpStatusCode.NotFound, wrongId.StatusCode);

        var token = await TokenAsync(student);
        var started = await StartAsync(student, url, token);
        Assert.Equal(1, started.AttemptNumber);
        Assert.Equal("InProgress", started.Status);
        Assert.Equal(TimeSpan.FromMinutes(10), started.ExpiresAt - started.StartedAt);
        var readUrl = AttemptUrl(url, started.AssessmentAttemptSqid);
        var active = await ReadAsync(student, readUrl);
        Assert.Equal(new[] { 2m, 3m, 5m }, active.Questions.Select(q => q.Points));
        Assert.Null(active.Result);
        var first = active.Questions[0].AttemptQuestionSqid;
        var second = active.Questions[1].AttemptQuestionSqid;
        var firstSave = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, AnswerUrl(readUrl, first), token, ChoiceTwo));
        await ExpectAsync(PostAsync(student, AnswerUrl(readUrl, first), token, ChoiceOne), HttpStatusCode.Conflict);
        var replay = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, AnswerUrl(readUrl, first), token, ChoiceTwo));
        Assert.Equal(firstSave, replay);
        await ExpectAsync(PostAsync(student, AnswerUrl(readUrl, first), token, """{"SelectedOptionId":"one"}""",
            firstSave.AnsweredAt), HttpStatusCode.OK);
        await ExpectAsync(PostAsync(student, AnswerUrl(readUrl, second), token, ChoiceTwo), HttpStatusCode.OK);

        using var reopened = await data.LoginAsync(data.Student);
        var restored = await ReadAsync(reopened, readUrl);
        Assert.Equal("one", restored.Questions[0].AnswerData!.SelectedOptionId);
        Assert.Equal("two", restored.Questions[1].AnswerData!.SelectedOptionId);
        Assert.Null(restored.Questions[2].AnswerData);
        Assert.Null(restored.Result);
        var beforeFinalize = await BodyAsync(reopened.GetAsync(ListUrl));
        Assert.DoesNotContain("bestScore", beforeFinalize);

        var final = await SuccessAsync<AssessmentAttemptDetailResponse>(PostAsync(student, readUrl + "/submit", token));
        Assert.Equal("Submitted", final.Status);
        Assert.Empty(final.Questions);
        if (showResults)
            Assert.Equal(new AssessmentAggregateResult(1, 3, 2, 10, 2), final.Result);
        else
            Assert.Null(final.Result);
        var repeat = await SuccessAsync<AssessmentAttemptDetailResponse>(PostAsync(student, readUrl + "/submit", token));
        Assert.Equal(final.Result, repeat.Result);
        Assert.InRange((repeat.SubmittedAt!.Value - final.SubmittedAt!.Value).Duration().Ticks, 0, 9);
        await ExpectAsync(PostAsync(student, AnswerUrl(readUrl, first), token, ChoiceTwo), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, url + "/start", token), HttpStatusCode.BadRequest);

        foreach (var body in new[] { await BodyAsync(student.GetAsync(readUrl)), await BodyAsync(student.GetAsync(ListUrl)),
                     await BodyAsync(student.GetAsync(url)) })
        {
            AssertNoKeys(body);
            if (!showResults)
            {
                Assert.DoesNotContain("\"result\"", body);
                Assert.DoesNotContain("bestScore", body);
                Assert.DoesNotContain("bestMaxScore", body);
            }
        }
        await using var db = await api.OpenDbAsync();
        var saved = await db.AssessmentAttempts.SingleAsync(a => a.AssessmentId == assessment.Id);
        Assert.Equal(2, saved.TotalScore);
    }

    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("instructor", HttpStatusCode.Forbidden)]
    [InlineData("admin", HttpStatusCode.NotFound)]
    [InlineData("unenrolled", HttpStatusCode.NotFound)]
    [InlineData("revoked", HttpStatusCode.NotFound)]
    [InlineData("draft course", HttpStatusCode.NotFound)]
    [InlineData("deleted course", HttpStatusCode.NotFound)]
    [InlineData("draft module", HttpStatusCode.NotFound)]
    [InlineData("deleted module", HttpStatusCode.NotFound)]
    [InlineData("draft activity", HttpStatusCode.NotFound)]
    [InlineData("deleted activity", HttpStatusCode.NotFound)]
    [InlineData("deleted content", HttpStatusCode.NotFound)]
    [InlineData("wrong type", HttpStatusCode.NotFound)]
    [InlineData("missing content", HttpStatusCode.NotFound)]
    public async Task AssessmentAccessIsRequiredOnEveryStudentPath(string reason, HttpStatusCode denied)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data);
        using var owner = await data.LoginAsync(data.Student);
        var url = Url(assessment.ActivityId);
        var token = await TokenAsync(owner);
        var attempt = await StartAsync(owner, url, token);
        var attemptUrl = AttemptUrl(url, attempt.AssessmentAttemptSqid);
        var question = (await ReadAsync(owner, attemptUrl)).Questions[0].AttemptQuestionSqid;
        await using (var db = await api.OpenDbAsync())
        {
            switch (reason)
            {
                case "admin":
                    (await db.Users.SingleAsync(u => u.Id == data.Unenrolled.Id)).Role = UserRoles.Admin;
                    break;
                case "revoked":
                    (await db.Enrollments.SingleAsync(e => e.CourseId == data.Course.Id)).IsDeleted = true;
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
                case "wrong type":
                    var activity = await db.CourseActivities.SingleAsync(a => a.Id == assessment.ActivityId);
                    activity.IsDeleted = reason == "deleted activity";
                    activity.IsPublished = reason != "draft activity";
                    if (reason == "wrong type") activity.Type = ActivityType.Lesson;
                    break;
                case "deleted content":
                    (await db.Assessments.SingleAsync(a => a.Id == assessment.Id)).IsDeleted = true;
                    break;
                case "missing content":
                    var other = new CourseActivity { ModuleId = data.MainModule.Id, OrderIndex = 21, Title = "Missing subtype",
                        Type = ActivityType.Assessment, IsPublished = true };
                    db.CourseActivities.Add(other);
                    await db.SaveChangesAsync();
                    url = Url(other.Id);
                    attemptUrl = AttemptUrl(url, attempt.AssessmentAttemptSqid);
                    break;
            }
            var expired = await db.AssessmentAttempts.SingleAsync(a => a.AssessmentId == assessment.Id);
            expired.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        using var client = reason switch
        {
            "anonymous" => api.CreateClient(),
            "instructor" => await data.LoginAsync(data.Owner),
            "unenrolled" or "admin" => await data.LoginAsync(data.Unenrolled),
            _ => await data.LoginAsync(data.Student)
        };
        var callerToken = reason == "anonymous" ? null : await TokenAsync(client);
        if (denied != HttpStatusCode.NotFound)
            await ExpectAsync(client.GetAsync(ListUrl), denied);
        else
        {
            var list = (await client.GetFromJsonAsync<AssessmentListResponse[]>(ListUrl))!;
            Assert.DoesNotContain(list, a => UrlForId(a.ActivityInfo.Id) == url);
        }
        await ExpectAsync(client.GetAsync(url), denied);
        await ExpectAsync(client.GetAsync(attemptUrl), denied);
        await ExpectAsync(PostAsync(client, url + "/start", callerToken), denied);
        await ExpectAsync(PostAsync(client, AnswerUrl(attemptUrl, question), callerToken, ChoiceOne), denied);
        await ExpectAsync(PostAsync(client, attemptUrl + "/submit", callerToken), denied);
        await AssertUnchangedAsync(assessment.Id);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task UnpublicationSuppressesDashboardWorkAndDoesNotPauseAnAttempt(bool moduleOnly, bool expire)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data);
        using var student = await data.LoginAsync(data.Student);
        using var owner = await data.LoginAsync(data.Owner);
        var ownerToken = await TokenAsync(owner);
        var before = (await student.GetFromJsonAsync<StudentStatsResponse>("/api/dashboard/student"))!;
        Assert.Equal(1, before.PendingAssessments);
        var url = Url(assessment.ActivityId);
        var attempt = await StartAsync(student, url, await TokenAsync(student));
        var attemptUrl = AttemptUrl(url, attempt.AssessmentAttemptSqid);

        var moduleId = api.Encode(data.MainModule.Id);
        if (moduleOnly)
            Assert.False((await InstructorModuleManagementTests.PublishAsync(owner, ownerToken, moduleId, false)).IsPublished);
        else
            await ExpectAsync(InstructorCourseManagementTests.SendAsync(owner, HttpMethod.Post, data.CourseUrl + "/unpublish", ownerToken), HttpStatusCode.OK);
        var hidden = (await student.GetFromJsonAsync<StudentStatsResponse>("/api/dashboard/student"))!;
        Assert.Equal(moduleOnly ? 1 : 0, hidden.ActiveCourses);
        Assert.Equal(0, hidden.PendingAssessments);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(attemptUrl), HttpStatusCode.NotFound);

        var expiredAt = DateTime.UtcNow.AddSeconds(-1);
        await using (var db = await api.OpenDbAsync())
        {
            var stored = await db.AssessmentAttempts.SingleAsync(a => a.AssessmentId == assessment.Id);
            Assert.Equal(AssessmentAttemptStatus.InProgress, stored.Status);
            Assert.InRange((attempt.ExpiresAt!.Value - stored.ExpiresAt!.Value).Duration().Ticks, 0, 9);
            if (expire)
            {
                stored.ExpiresAt = expiredAt; // Simulate a deadline passing during unpublication.
                await db.SaveChangesAsync();
            }
        }
        await ExpectAsync(student.GetAsync(attemptUrl), HttpStatusCode.NotFound);
        if (moduleOnly)
            Assert.True((await InstructorModuleManagementTests.PublishAsync(owner, ownerToken, moduleId, true)).IsPublished);
        else
            await ExpectAsync(InstructorCourseManagementTests.SendAsync(owner, HttpMethod.Post, data.CourseUrl + "/publish", ownerToken), HttpStatusCode.OK);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.OK);
        var restored = await ReadAsync(student, attemptUrl);
        Assert.Equal(expire ? "Expired" : "InProgress", restored.Status);
        Assert.Equal(attempt.AssessmentAttemptSqid, restored.AssessmentAttemptSqid);
        Assert.InRange((restored.ExpiresAt!.Value - (expire ? expiredAt : attempt.ExpiresAt!.Value)).Duration().Ticks, 0, 9);
    }

    [Fact]
    public async Task WrongActivityQuestionAndOwnerCannotFinalizeExpiredAttempt()
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, enrollPeer: true);
        await using var db = await api.OpenDbAsync();
        var another = new Assessment
        {
            Activity = new CourseActivity { ModuleId = data.MainModule.Id, OrderIndex = 21, Title = "Another assessment",
                Type = ActivityType.Assessment, IsPublished = true },
            TimeLimitMinutes = 10,
            Questions = [MakeQuestion(0, 2)]
        };
        db.Assessments.Add(another);
        await db.SaveChangesAsync();

        using var student = await data.LoginAsync(data.Student);
        using var peer = await data.LoginAsync(data.Unenrolled);
        var studentToken = await TokenAsync(student);
        var peerToken = await TokenAsync(peer);
        var url = Url(assessment.ActivityId);
        var started = await StartAsync(student, url, studentToken);
        var attemptUrl = AttemptUrl(url, started.AssessmentAttemptSqid);
        var studentQuestion = (await ReadAsync(student, attemptUrl)).Questions[0].AttemptQuestionSqid;
        var peerStart = await StartAsync(peer, url, peerToken);
        var peerUrl = AttemptUrl(url, peerStart.AssessmentAttemptSqid);
        var peerQuestion = (await ReadAsync(peer, peerUrl)).Questions[0].AttemptQuestionSqid;
        var wrongUrl = AttemptUrl(Url(another.ActivityId), started.AssessmentAttemptSqid);
        var owned = await db.AssessmentAttempts.SingleAsync(a => a.AssessmentId == assessment.Id && a.StudentId == data.Student.Id);
        owned.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();

        await ExpectAsync(student.GetAsync(wrongUrl), HttpStatusCode.NotFound);
        await ExpectAsync(PostAsync(student, wrongUrl + "/submit", studentToken), HttpStatusCode.NotFound);
        await ExpectAsync(PostAsync(student, AnswerUrl(wrongUrl, studentQuestion), studentToken, ChoiceOne), HttpStatusCode.NotFound);
        await ExpectAsync(PostAsync(student, AnswerUrl(attemptUrl, peerQuestion), studentToken, ChoiceOne), HttpStatusCode.NotFound);
        await ExpectAsync(peer.GetAsync(attemptUrl), HttpStatusCode.NotFound);
        await ExpectAsync(PostAsync(peer, AnswerUrl(attemptUrl, studentQuestion), peerToken, ChoiceOne), HttpStatusCode.NotFound);
        await ExpectAsync(PostAsync(peer, attemptUrl + "/submit", peerToken), HttpStatusCode.NotFound);
        await db.Entry(owned).ReloadAsync();
        Assert.Equal(AssessmentAttemptStatus.InProgress, owned.Status);
        Assert.Null(owned.TotalScore);
    }

    [Theory]
    [InlineData("start", false)]
    [InlineData("start", true)]
    [InlineData("answer", false)]
    [InlineData("answer", true)]
    [InlineData("submit", false)]
    [InlineData("submit", true)]
    public async Task MissingOrMismatchedAntiforgeryCannotWrite(string operation, bool mismatched)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data);
        var url = Url(assessment.ActivityId);
        using var student = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        string path;
        if (operation == "start")
            path = url + "/start";
        else
        {
            var started = await StartAsync(student, url, token);
            var attempt = AttemptUrl(url, started.AssessmentAttemptSqid);
            path = operation == "submit" ? attempt + "/submit" :
                AnswerUrl(attempt, (await ReadAsync(student, attempt)).Questions[0].AttemptQuestionSqid);
        }
        using var independent = await data.LoginAsync(data.Student);
        var invalid = mismatched ? await TokenAsync(independent) : null;
        await ExpectAsync(PostAsync(student, path, invalid, operation == "answer" ? ChoiceOne : null), HttpStatusCode.BadRequest);

        if (operation == "start")
            await AssertNoAttemptAsync(assessment.Id);
        else
            await AssertUnchangedAsync(assessment.Id);
    }

    [Theory]
    [InlineData("upcoming")]
    [InlineData("closed")]
    [InlineData("password")]
    [InlineData("unsupported")]
    [InlineData("empty")]
    [InlineData("points")]
    [InlineData("malformed multiple-select")]
    [InlineData("malformed short text")]
    [InlineData("malformed true/false")]
    public async Task UnavailableAssessmentsDoNotConsumeAnAttempt(string reason)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, reason: reason);
        using var student = await data.LoginAsync(data.Student);
        var url = Url(assessment.ActivityId);
        var detail = (await student.GetFromJsonAsync<AssessmentResponse>(url))!;
        var token = await TokenAsync(student);
        if (reason == "password")
        {
            Assert.True(detail.PasswordRequired);
            Assert.Null(detail.ParticipationUnavailableReason);
            await ExpectAsync(StartRequestAsync(student, url, token, "fixture-secret"), HttpStatusCode.BadRequest);
        }
        else if (reason is not ("upcoming" or "closed"))
            Assert.NotNull(detail.ParticipationUnavailableReason);
        await ExpectAsync(PostAsync(student, url + "/start", token), HttpStatusCode.BadRequest);
        await AssertNoAttemptAsync(assessment.Id);
    }

    [Fact]
    public async Task ConcurrentStartsAndResumeRetainFixedDeadlineAcrossCutoffAndConfigChanges()
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data);
        var url = Url(assessment.ActivityId);
        await using var db = await api.OpenDbAsync();
        var tracked = await db.Assessments.SingleAsync(a => a.Id == assessment.Id);
        tracked.AvailableUntil = DateTime.UtcNow.AddMinutes(1);
        await db.SaveChangesAsync();
        using var first = await data.LoginAsync(data.Student);
        using var second = await data.LoginAsync(data.Student);
        var token1 = await TokenAsync(first);
        var token2 = await TokenAsync(second);
        var starts = await Task.WhenAll(StartAsync(first, url, token1), StartAsync(second, url, token2));
        Assert.Equal(starts[0].AssessmentAttemptSqid, starts[1].AssessmentAttemptSqid);
        Assert.Single(await db.AssessmentAttempts.Where(a => a.AssessmentId == assessment.Id).ToListAsync());
        Assert.True(starts[0].StartedAt < tracked.AvailableUntil);
        Assert.True(starts[0].ExpiresAt > tracked.AvailableUntil);
        Assert.Equal(TimeSpan.FromMinutes(10), starts[0].ExpiresAt - starts[0].StartedAt);

        tracked.AvailableUntil = DateTime.UtcNow.AddSeconds(-1);
        tracked.TimeLimitMinutes = 1;
        await db.SaveChangesAsync();
        var resume = await StartAsync(second, url, token2);
        Assert.Equal(starts[0].AssessmentAttemptSqid, resume.AssessmentAttemptSqid);
        Assert.Equal("InProgress", resume.Status);
        Assert.InRange((starts[0].ExpiresAt!.Value - resume.ExpiresAt!.Value).Duration().Ticks, 0, 9);
        Assert.Equal(3, (await ReadAsync(second, AttemptUrl(url, resume.AssessmentAttemptSqid))).Questions.Count);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("answer")]
    [InlineData("submit")]
    public async Task ExpirationFinalizesOnlyAnswersSavedBeforeTheDeadline(string firstRequest)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data);
        using var student = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        var url = Url(assessment.ActivityId);
        var started = await StartAsync(student, url, token);
        var attempt = AttemptUrl(url, started.AssessmentAttemptSqid);
        var question = (await ReadAsync(student, attempt)).Questions[0].AttemptQuestionSqid;
        await ExpectAsync(PostAsync(student, AnswerUrl(attempt, question), token, ChoiceOne), HttpStatusCode.OK);
        await using var db = await api.OpenDbAsync();
        var tracked = await db.AssessmentAttempts.SingleAsync(a => a.AssessmentId == assessment.Id);
        tracked.ExpiresAt = DateTime.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();

        if (firstRequest == "answer")
            await ExpectAsync(PostAsync(student, AnswerUrl(attempt, question), token, ChoiceTwo), HttpStatusCode.BadRequest);
        else if (firstRequest == "submit")
            await ExpectAsync(PostAsync(student, attempt + "/submit", token), HttpStatusCode.OK);
        var final = await ReadAsync(student, attempt);
        Assert.Equal("Expired", final.Status);
        Assert.Equal(final.ExpiresAt, final.SubmittedAt);
        Assert.Equal(new AssessmentAggregateResult(1, 3, 2, 10, 2), final.Result);
        var repeated = await SuccessAsync<AssessmentAttemptDetailResponse>(PostAsync(student, attempt + "/submit", token));
        Assert.Equal(final.Result, repeated.Result);
        Assert.Equal(final.SubmittedAt, repeated.SubmittedAt);
        await ExpectAsync(PostAsync(student, AnswerUrl(attempt, question), token, ChoiceTwo), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ConcurrentAnswerAndSubmitsProduceOneConsistentResultUsingAttemptPoints()
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data);
        using var first = await data.LoginAsync(data.Student);
        using var second = await data.LoginAsync(data.Student);
        using var third = await data.LoginAsync(data.Student);
        var token1 = await TokenAsync(first);
        var token2 = await TokenAsync(second);
        var token3 = await TokenAsync(third);
        var url = Url(assessment.ActivityId);
        var started = await StartAsync(first, url, token1);
        var attemptUrl = AttemptUrl(url, started.AssessmentAttemptSqid);
        var attempt = await ReadAsync(first, attemptUrl);
        var answerUrl = AnswerUrl(attemptUrl, attempt.Questions[0].AttemptQuestionSqid);
        await using var db = await api.OpenDbAsync();
        var source = await db.AssessmentQuestions.FirstAsync(q => q.AssessmentId == assessment.Id && q.OrderIndex == 0);
        source.Points = 50;
        await db.SaveChangesAsync();
        var replies = await Task.WhenAll(PostAsync(first, answerUrl, token1, ChoiceOne),
            PostAsync(second, attemptUrl + "/submit", token2), PostAsync(third, attemptUrl + "/submit", token3));
        using var answer = replies[0];
        using var submit1 = replies[1];
        using var submit2 = replies[2];
        Assert.Contains(answer.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
        var accepted = answer.StatusCode == HttpStatusCode.OK;
        submit1.EnsureSuccessStatusCode();
        submit2.EnsureSuccessStatusCode();
        var firstResult = (await submit1.Content.ReadFromJsonAsync<AssessmentAttemptDetailResponse>())!;
        var secondResult = (await submit2.Content.ReadFromJsonAsync<AssessmentAttemptDetailResponse>())!;
        Assert.Equal(new AssessmentAggregateResult(accepted ? 1 : 0, 3, accepted ? 2 : 0, 10, accepted ? 2 : 0), firstResult.Result);
        Assert.Equal(firstResult.Result, secondResult.Result);
        Assert.Equal(firstResult.Result, (await ReadAsync(first, attemptUrl)).Result);
        Assert.Single(await db.AssessmentAttempts.Where(a => a.AssessmentId == assessment.Id).ToListAsync());
    }

    [Fact]
    public async Task MalformedSavesAreRejectedAndAnAtomicGradingFailureDoesNotPersistPartialResults()
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data);
        using var student = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        var url = Url(assessment.ActivityId);
        var start = await StartAsync(student, url, token);
        var attemptUrl = AttemptUrl(url, start.AssessmentAttemptSqid);
        var questions = (await ReadAsync(student, attemptUrl)).Questions;
        var answerUrl = AnswerUrl(attemptUrl, questions[0].AttemptQuestionSqid);
        await ExpectAsync(PostAsync(student, answerUrl, token, "[]"), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, answerUrl, token, """{"selectedOptionId":"foreign"}"""), HttpStatusCode.BadRequest);
        Assert.Null((await ReadAsync(student, attemptUrl)).Questions[0].AnswerData);
        await ExpectAsync(PostAsync(student, answerUrl, token, ChoiceOne), HttpStatusCode.OK);
        await ExpectAsync(PostAsync(student, AnswerUrl(attemptUrl, questions[1].AttemptQuestionSqid), token, ChoiceOne), HttpStatusCode.OK);

        await using var db = await api.OpenDbAsync();
        var legacy = await db.AttemptAnswers.SingleAsync(a => a.AttemptQuestion.Attempt.AssessmentId == assessment.Id
            && a.AttemptQuestion.OrderIndex == 1);
        legacy.AnswerData = JsonDocument.Parse("""{"selectedOptionId":"no-longer-valid"}""");
        await db.SaveChangesAsync();
        await ExpectAsync(PostAsync(student, attemptUrl + "/submit", token), HttpStatusCode.BadRequest);
        var attempt = await db.AssessmentAttempts.AsNoTracking().SingleAsync(a => a.AssessmentId == assessment.Id);
        Assert.Equal(AssessmentAttemptStatus.InProgress, attempt.Status);
        Assert.Null(attempt.SubmittedAt);
        Assert.Null(attempt.TotalScore);
        var answers = await db.AttemptAnswers.AsNoTracking()
            .Where(a => a.AttemptQuestion.AttemptId == attempt.Id).ToListAsync();
        Assert.All(answers, a => { Assert.Null(a.EarnedPoints); Assert.Null(a.GradedAt); Assert.Null(a.IsCorrect); });
        await ExpectAsync(PostAsync(student, AnswerUrl(attemptUrl, questions[1].AttemptQuestionSqid), token, ChoiceOne,
            legacy.AnsweredAt), HttpStatusCode.OK);
        var recovered = await SuccessAsync<AssessmentAttemptDetailResponse>(PostAsync(student, attemptUrl + "/submit", token));
        Assert.Equal(new AssessmentAggregateResult(2, 3, 5, 10, 5), recovered.Result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MixedAnswersRestoreAndClearWithVersionsBeforeWeightedFinalization(bool showResults)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, showResults: showResults, mixed: true);
        using var student = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        var url = Url(assessment.ActivityId);
        Assert.Null((await student.GetFromJsonAsync<AssessmentResponse>(url))!.ParticipationUnavailableReason);
        var started = await StartAsync(student, url, token);
        var attempt = AttemptUrl(url, started.AssessmentAttemptSqid);
        var first = await ReadAsync(student, attempt);
        Assert.Equal(new[] { "MultipleChoice", "MultipleSelect", "ShortAnswer", "ShortAnswer" },
            first.Questions.Select(q => q.QuestionType));
        Assert.Equal(new[] { 2m, 3m, 5m, 7m }, first.Questions.Select(q => q.Points));
        Assert.Empty(first.Questions[2].QuestionData.RootElement.EnumerateObject());
        Assert.Empty(first.Questions[3].QuestionData.RootElement.EnumerateObject());
        Assert.All(first.Questions[1].QuestionData.RootElement.GetProperty("options").EnumerateArray(),
            option => Assert.Equal(new[] { "id", "text" }, option.EnumerateObject().Select(field => field.Name)));
        var answerUrls = first.Questions.Select(q => AnswerUrl(attempt, q.AttemptQuestionSqid)).ToArray();

        await ExpectAsync(PostAsync(student, answerUrls[1], token, """{"selectedOptionIds":["one","one"]}"""), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, answerUrls[1], token, """{"selectedOptionIds":["foreign"]}"""), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, answerUrls[2], token, """{"text":null}"""), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, answerUrls[0], token, ChoiceOne), HttpStatusCode.OK);
        const string selection = """{"SelectedOptionIds":["three","one"]}""";
        var selected = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, answerUrls[1], token, selection));
        Assert.Equal(new[] { "one", "three" }, selected.SelectedOptionIds);
        var replay = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, answerUrls[1], token,
            """{"selectedOptionIds":["one","three"]}"""));
        Assert.Equal(selected.AnsweredAt, replay.AnsweredAt);
        await ExpectAsync(PostAsync(student, answerUrls[1], token, """{"selectedOptionIds":["one"]}"""), HttpStatusCode.Conflict);
        var text = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, answerUrls[2], token, """{"Text":" Alpha Beta "}"""));
        var text2 = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, answerUrls[3], token, """{"text":"  ALTERNATIVE  "}"""));

        using var reopened = await data.LoginAsync(data.Student);
        Assert.Equal(started.AssessmentAttemptSqid, (await StartAsync(reopened, url, await TokenAsync(reopened))).AssessmentAttemptSqid);
        var restored = await ReadAsync(reopened, attempt);
        Assert.Equal("one", restored.Questions[0].AnswerData!.SelectedOptionId);
        Assert.Equal(selected.SelectedOptionIds, restored.Questions[1].AnswerData!.SelectedOptionIds);
        Assert.Equal(" Alpha Beta ", restored.Questions[2].AnswerData!.Text);
        Assert.Equal("  ALTERNATIVE  ", restored.Questions[3].AnswerData!.Text);

        var clear = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, answerUrls[1], token,
            """{"selectedOptionIds":[]}""", selected.AnsweredAt));
        Assert.Empty(clear.SelectedOptionIds!);
        Assert.True(clear.AnsweredAt > selected.AnsweredAt);
        await ExpectAsync(PostAsync(student, answerUrls[1], token, selection, selected.AnsweredAt), HttpStatusCode.Conflict);
        var clearText = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, answerUrls[3], token,
            """{"text":"  \t  "}""", text2.AnsweredAt));
        Assert.Equal("", clearText.Text);
        Assert.True(clearText.AnsweredAt > text2.AnsweredAt);
        await ExpectAsync(PostAsync(student, answerUrls[3], token, """{"text":"  ALTERNATIVE  "}""", text2.AnsweredAt), HttpStatusCode.Conflict);
        var cleared = await ReadAsync(reopened, attempt);
        Assert.Empty(cleared.Questions[1].AnswerData!.SelectedOptionIds!);
        Assert.Equal(clear.AnsweredAt, cleared.Questions[1].AnsweredAt);
        Assert.Equal("", cleared.Questions[3].AnswerData!.Text);
        Assert.Equal(clearText.AnsweredAt, cleared.Questions[3].AnsweredAt);

        await ExpectAsync(PostAsync(student, answerUrls[1], token, selection, clear.AnsweredAt), HttpStatusCode.OK);
        await ExpectAsync(PostAsync(student, answerUrls[2], token, """{"text":"Alpha Beta"}""", text.AnsweredAt), HttpStatusCode.OK);
        var body = await BodyAsync(PostAsync(student, attempt + "/submit", token));
        AssertNoKeys(body);
        var final = JsonSerializer.Deserialize<AssessmentAttemptDetailResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Empty(final.Questions);
        Assert.Equal("Submitted", final.Status);
        Assert.Equal(showResults ? new AssessmentAggregateResult(3, 4, 10, 17, 5.88m) : null, final.Result);
        if (!showResults)
        {
            Assert.DoesNotContain("\"result\"", body);
            Assert.DoesNotContain("\"bestScore\"", await BodyAsync(student.GetAsync(ListUrl)));
        }
        await using var db = await api.OpenDbAsync();
        Assert.Equal(10, (await db.AssessmentAttempts.SingleAsync(a => a.AssessmentId == assessment.Id)).TotalScore);
        var clearedText = await db.AttemptAnswers.SingleAsync(a =>
            a.AttemptQuestion.Attempt.AssessmentId == assessment.Id && a.AttemptQuestion.OrderIndex == 3);
        Assert.False(clearedText.IsCorrect);
        Assert.Equal(0, clearedText.EarnedPoints);
        var source = await db.AssessmentQuestions.SingleAsync(q => q.AssessmentId == assessment.Id && q.OrderIndex == 1);
        source.IsDeleted = true;
        await db.SaveChangesAsync();
        Assert.Equal(final.Result, (await ReadAsync(reopened, attempt)).Result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidSourceCannotShrinkOrFinalizeAnActiveAttempt(bool softDelete)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, mixed: true);
        using var student = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        var url = Url(assessment.ActivityId);
        var started = await StartAsync(student, url, token);
        var attempt = AttemptUrl(url, started.AssessmentAttemptSqid);
        var first = (await ReadAsync(student, attempt)).Questions[0].AttemptQuestionSqid;
        var saved = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, AnswerUrl(attempt, first), token, ChoiceOne));
        await using var db = await api.OpenDbAsync();
        var source = await db.AssessmentQuestions.SingleAsync(q => q.AssessmentId == assessment.Id && q.OrderIndex == 2);
        if (softDelete)
            source.IsDeleted = true;
        else
            source.QuestionData = JsonDocument.Parse("""{"acceptedAnswers":[]}""");
        await db.SaveChangesAsync();

        Assert.NotNull((await student.GetFromJsonAsync<AssessmentResponse>(url))!.ParticipationUnavailableReason);
        await ExpectAsync(student.GetAsync(attempt), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, url + "/start", token), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, attempt + "/submit", token), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, AnswerUrl(attempt, first), token, ChoiceTwo, saved.AnsweredAt), HttpStatusCode.BadRequest);
        await ExpectAsync(FlagAsync(student, attempt, first, token, true), HttpStatusCode.BadRequest);
        var persisted = await db.AssessmentAttempts.Include(a => a.Questions).ThenInclude(q => q.Answer)
            .SingleAsync(a => a.AssessmentId == assessment.Id);
        Assert.Equal(AssessmentAttemptStatus.InProgress, persisted.Status);
        Assert.Null(persisted.TotalScore);
        Assert.Null(persisted.SubmittedAt);
        Assert.Equal(4, persisted.Questions.Count);
        Assert.Equal(17, persisted.Questions.Sum(q => q.Points));
        var question = persisted.Questions.Single(q => q.OrderIndex == 0);
        Assert.False(question.IsFlagged);
        Assert.Equal(saved.AnsweredAt, question.Answer!.AnsweredAt);
        Assert.Null(question.Answer.GradedAt);
    }

    [Fact]
    public async Task QuestionFlagsPersistIndependentlyAndRequireAnAuthorizedExplicitValue()
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, enrollPeer: true, mixed: true);
        using var student = await data.LoginAsync(data.Student);
        using var peer = await data.LoginAsync(data.Unenrolled);
        var token = await TokenAsync(student);
        var peerToken = await TokenAsync(peer);
        var url = Url(assessment.ActivityId);
        var started = await StartAsync(student, url, token);
        var attempt = AttemptUrl(url, started.AssessmentAttemptSqid);
        var question = (await ReadAsync(student, attempt)).Questions[1].AttemptQuestionSqid;
        await ExpectAsync(FlagAsync(student, attempt, question, null, true), HttpStatusCode.BadRequest);
        await ExpectAsync(FlagAsync(peer, attempt, question, peerToken, true), HttpStatusCode.NotFound);
        var peerAttempt = AttemptUrl(url, (await StartAsync(peer, url, peerToken)).AssessmentAttemptSqid);
        var foreignQuestion = (await ReadAsync(peer, peerAttempt)).Questions[1].AttemptQuestionSqid;
        await ExpectAsync(FlagAsync(student, attempt, foreignQuestion, token, true), HttpStatusCode.NotFound);
        await ExpectAsync(PostJsonAsync(student, FlagUrl(attempt, question), token, "{}"), HttpStatusCode.BadRequest);
        await ExpectAsync(PostJsonAsync(student, FlagUrl(attempt, question), token, """{"isFlagged":"true"}"""), HttpStatusCode.BadRequest);
        Assert.True((await SuccessAsync<AttemptQuestionFlagResponse>(FlagAsync(student, attempt, question, token, true))).IsFlagged);
        Assert.True((await SuccessAsync<AttemptQuestionFlagResponse>(FlagAsync(student, attempt, question, token, true))).IsFlagged);

        using var reopened = await data.LoginAsync(data.Student);
        var flagged = (await ReadAsync(reopened, attempt)).Questions[1];
        Assert.True(flagged.IsFlagged);
        Assert.Null(flagged.AnswerData);
        Assert.Null(flagged.AnsweredAt);
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.AttemptAnswers.AnyAsync(a => a.AttemptQuestion.Attempt.AssessmentId == assessment.Id));

        var saved = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, AnswerUrl(attempt, question), token,
            """{"selectedOptionIds":["one","three"]}"""));
        Assert.False((await SuccessAsync<AttemptQuestionFlagResponse>(FlagAsync(student, attempt, question, token, false))).IsFlagged);
        var unflagged = (await ReadAsync(reopened, attempt)).Questions[1];
        Assert.False(unflagged.IsFlagged);
        Assert.Equal(saved.AnsweredAt, unflagged.AnsweredAt);
        Assert.Equal(saved.SelectedOptionIds, unflagged.AnswerData!.SelectedOptionIds);
        var final = await SuccessAsync<AssessmentAttemptDetailResponse>(PostAsync(student, attempt + "/submit", token));
        Assert.Equal(new AssessmentAggregateResult(1, 4, 3, 17, 1.76m), final.Result);
        Assert.Empty(final.Questions);
        await ExpectAsync(FlagAsync(student, attempt, question, token, true), HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlagsAndTextWritesCoordinateWithFinalization(bool expired)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, mixed: true);
        using var student = await data.LoginAsync(data.Student);
        using var flagClient = await data.LoginAsync(data.Student);
        using var finalClient = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        var flagToken = await TokenAsync(flagClient);
        var finalToken = await TokenAsync(finalClient);
        var url = Url(assessment.ActivityId);
        var attempt = AttemptUrl(url, (await StartAsync(student, url, token)).AssessmentAttemptSqid);
        var textQuestion = (await ReadAsync(student, attempt)).Questions[2].AttemptQuestionSqid;
        await using var db = await api.OpenDbAsync();
        if (expired)
        {
            var tracked = await db.AssessmentAttempts.SingleAsync(a => a.AssessmentId == assessment.Id);
            tracked.ExpiresAt = DateTime.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
        }

        var replies = await Task.WhenAll(
            PostAsync(student, AnswerUrl(attempt, textQuestion), token, """{"text":"Alpha Beta"}"""),
            FlagAsync(flagClient, attempt, textQuestion, flagToken, true),
            PostAsync(finalClient, attempt + "/submit", finalToken));
        using var answer = replies[0];
        using var flag = replies[1];
        using var final = replies[2];
        if (expired)
        {
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, flag.StatusCode);
        }
        Assert.Contains(answer.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
        Assert.Contains(flag.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
        final.EnsureSuccessStatusCode();
        var completed = (await final.Content.ReadFromJsonAsync<AssessmentAttemptDetailResponse>())!;
        var answerAccepted = answer.StatusCode == HttpStatusCode.OK;
        Assert.Equal(expired ? "Expired" : "Submitted", completed.Status);
        Assert.Equal(new AssessmentAggregateResult(answerAccepted ? 1 : 0, 4, answerAccepted ? 5 : 0, 17,
            answerAccepted ? 2.94m : 0), completed.Result);
        var row = await db.AttemptQuestions.AsNoTracking().Include(q => q.Answer)
            .SingleAsync(q => q.Attempt.AssessmentId == assessment.Id && q.OrderIndex == 2);
        Assert.Equal(flag.StatusCode == HttpStatusCode.OK, row.IsFlagged);
        Assert.Equal(answerAccepted, row.Answer is not null);
    }

    [Fact]
    public async Task PasswordManagementUsesActualCourseOwnerEvenWhenAnUnrelatedModuleIdMatches()
    {
        await using var data = new WorkspaceData(api);
        await using var other = new WorkspaceData(api);
        var assessment = await SeedAsync(data, separateActivity: true);
        await other.SeedAsync();
        Assert.NotEqual(data.MainModule.Id, assessment.ActivityId);
        await using var db = await api.OpenDbAsync();
        db.CourseModules.Add(new CourseModule
        {
            Id = assessment.ActivityId, CourseId = other.Course.Id, Title = "Unrelated module", OrderIndex = 99
        });
        await db.SaveChangesAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var unrelated = await other.LoginAsync(other.Owner);
        using var student = await data.LoginAsync(data.Student);
        var url = Url(assessment.ActivityId) + "/password";
        var ownerToken = await TokenAsync(owner);
        var otherToken = await TokenAsync(unrelated);
        const string initial = "  First Case  ";
        const string rotated = "Second";

        await ExpectAsync(unrelated.GetAsync(url), HttpStatusCode.NotFound);
        await ExpectAsync(PostJsonAsync(unrelated, url, otherToken, JsonSerializer.Serialize(initial)), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.Forbidden);
        await ExpectAsync(PostJsonAsync(owner, url, null, JsonSerializer.Serialize(initial)), HttpStatusCode.BadRequest);
        await ExpectAsync(PostJsonAsync(owner, url, ownerToken, """{"password":"wrong shape"}"""), HttpStatusCode.BadRequest);
        Assert.Equal("""{"passwordRequired":false}""", await BodyAsync(owner.GetAsync(url)));
        Assert.Equal("""{"passwordRequired":true}""",
            await BodyAsync(PostJsonAsync(owner, url, ownerToken, JsonSerializer.Serialize(initial))));
        Assert.Equal("""{"passwordRequired":true}""", await BodyAsync(owner.GetAsync(url)));
        var stored = await db.Assessments.AsNoTracking().SingleAsync(a => a.Id == assessment.Id);
        Assert.Null(stored.AccessPassword);
        Assert.True(AssessmentPassword.Verify(stored.AccessPasswordHash, initial));

        Assert.Equal("""{"passwordRequired":true}""",
            await BodyAsync(PostJsonAsync(owner, url, ownerToken, JsonSerializer.Serialize(rotated))));
        stored = await db.Assessments.AsNoTracking().SingleAsync(a => a.Id == assessment.Id);
        Assert.True(AssessmentPassword.Verify(stored.AccessPasswordHash, rotated));
        Assert.False(AssessmentPassword.Verify(stored.AccessPasswordHash, initial));
        Assert.Equal("""{"passwordRequired":false}""",
            await BodyAsync(PostJsonAsync(owner, url, ownerToken, JsonSerializer.Serialize(""))));
        Assert.Null((await db.Assessments.AsNoTracking().SingleAsync(a => a.Id == assessment.Id)).AccessPasswordHash);

        var activity = await db.CourseActivities.SingleAsync(a => a.Id == assessment.ActivityId);
        Assert.False(activity.IsPublished);
        activity.IsDeleted = true;
        await db.SaveChangesAsync();
        await ExpectAsync(owner.GetAsync(url), HttpStatusCode.NotFound);
        await ExpectAsync(PostJsonAsync(owner, url, ownerToken, JsonSerializer.Serialize(rotated)), HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProtectedRetakesRequireTheCurrentPasswordAndKeepPreviousResults(bool showResults)
    {
        await using var data = new WorkspaceData(api);
        const string original = " First Case ";
        const string current = "Second Case";
        var assessment = await SeedAsync(data, showResults: showResults, mixed: true, maxAttempts: 2, password: original);
        using var student = await data.LoginAsync(data.Student);
        using var otherTab = await data.LoginAsync(data.Student);
        using var owner = await data.LoginAsync(data.Owner);
        using var peer = await data.LoginAsync(data.Unenrolled);
        var token = await TokenAsync(student);
        var otherToken = await TokenAsync(otherTab);
        var url = Url(assessment.ActivityId);
        var detail = await BodyAsync(student.GetAsync(url));
        AssertNoKeys(detail);
        Assert.DoesNotContain(original, detail);
        var metadata = JsonSerializer.Deserialize<AssessmentResponse>(detail, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.True(metadata.PasswordRequired);
        Assert.Equal(0, metadata.AttemptsUsed);
        Assert.Null(metadata.ParticipationUnavailableReason);
        var list = await BodyAsync(student.GetAsync(ListUrl));
        AssertNoKeys(list);
        Assert.Contains("\"passwordRequired\":true", list);
        await ExpectAsync(peer.GetAsync(url), HttpStatusCode.NotFound);
        await ExpectAsync(PostAsync(student, url + "/start", token), HttpStatusCode.BadRequest);
        await ExpectAsync(PostJsonAsync(student, url + "/start", token, """{"password":5}"""), HttpStatusCode.BadRequest);
        await ExpectAsync(StartRequestAsync(student, url, token, original.Trim()), HttpStatusCode.BadRequest);
        await AssertNoAttemptAsync(assessment.Id);
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.AttemptQuestions.AnyAsync(q => q.Attempt.AssessmentId == assessment.Id));

        var starts = await Task.WhenAll(
            SuccessAsync<AssessmentAttemptResponse>(StartRequestAsync(student, url, token, original)),
            SuccessAsync<AssessmentAttemptResponse>(StartRequestAsync(otherTab, url, otherToken, original)));
        var first = starts[0];
        Assert.Equal(first.AssessmentAttemptSqid, starts[1].AssessmentAttemptSqid);
        Assert.Equal(TimeSpan.FromMinutes(10), first.ExpiresAt - first.StartedAt);
        await ExpectAsync(PostJsonAsync(owner, url + "/password", await TokenAsync(owner), JsonSerializer.Serialize(current)), HttpStatusCode.OK);
        var firstUrl = AttemptUrl(url, first.AssessmentAttemptSqid);
        await ExpectAsync(peer.GetAsync(firstUrl), HttpStatusCode.NotFound);
        Assert.Equal(first.AssessmentAttemptSqid, (await StartAsync(student, url, token)).AssessmentAttemptSqid);
        var question = (await ReadAsync(student, firstUrl)).Questions[0].AttemptQuestionSqid;
        await ExpectAsync(PostAsync(student, AnswerUrl(firstUrl, question), token, ChoiceOne), HttpStatusCode.OK);
        await ExpectAsync(FlagAsync(student, firstUrl, question, token, true), HttpStatusCode.OK);
        var completed = await SuccessAsync<AssessmentAttemptDetailResponse>(PostAsync(student, firstUrl + "/submit", token));
        Assert.Equal(showResults ? new AssessmentAggregateResult(1, 4, 2, 17, 1.18m) : null, completed.Result);
        await ExpectAsync(StartRequestAsync(student, url, token, current), HttpStatusCode.Conflict);
        await ExpectAsync(StartRequestAsync(student, url, token, original, first.AssessmentAttemptSqid), HttpStatusCode.BadRequest);
        Assert.Single(await db.AssessmentAttempts.Where(a => a.AssessmentId == assessment.Id).ToListAsync());

        var retakes = await Task.WhenAll(
            SuccessAsync<AssessmentAttemptResponse>(StartRequestAsync(student, url, token, current, first.AssessmentAttemptSqid)),
            SuccessAsync<AssessmentAttemptResponse>(StartRequestAsync(otherTab, url, otherToken, current, first.AssessmentAttemptSqid)));
        Assert.Equal(retakes[0].AssessmentAttemptSqid, retakes[1].AssessmentAttemptSqid);
        Assert.Equal(2, retakes[0].AttemptNumber);
        var activeOverview = (await student.GetFromJsonAsync<AssessmentResponse>(url))!;
        Assert.Equal(first.AssessmentAttemptSqid, activeOverview.LatestCompletedAttemptSqid);
        Assert.Equal(retakes[0].AssessmentAttemptSqid, activeOverview.LatestAttemptSqid);
        var secondUrl = AttemptUrl(url, retakes[0].AssessmentAttemptSqid);
        await ExpectAsync(PostAsync(student, secondUrl + "/submit", token), HttpStatusCode.OK);
        await ExpectAsync(StartRequestAsync(student, url, token, current, retakes[0].AssessmentAttemptSqid), HttpStatusCode.BadRequest);
        Assert.Equal(completed.Result, (await ReadAsync(student, firstUrl)).Result);
        var summary = Assert.Single((await student.GetFromJsonAsync<AssessmentListResponse[]>(ListUrl))!);
        Assert.Equal(2, summary.AttemptsUsed);
        Assert.Equal(retakes[0].AssessmentAttemptSqid, summary.LatestCompletedAttemptSqid);
        Assert.Equal(showResults ? 2m : (decimal?)null, summary.BestScore);
        Assert.Equal(showResults ? 17m : (decimal?)null, summary.BestMaxScore);
        if (!showResults)
            Assert.DoesNotContain("\"result\"", await BodyAsync(student.GetAsync(secondUrl)));

        await db.Enrollments.Where(e => e.CourseId == data.Course.Id && e.UserId == data.Student.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(e => e.IsDeleted, true));
        await ExpectAsync(student.GetAsync(firstUrl), HttpStatusCode.NotFound);
        await ExpectAsync(StartRequestAsync(student, url, token, current, retakes[0].AssessmentAttemptSqid), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ExpiredResumeAndConcurrentStaleStartsDoNotConsumeTheRetake()
    {
        await using var data = new WorkspaceData(api);
        const string password = "Expiry test";
        var assessment = await SeedAsync(data, maxAttempts: 2, password: password);
        using var student = await data.LoginAsync(data.Student);
        using var otherTab = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        var otherToken = await TokenAsync(otherTab);
        var url = Url(assessment.ActivityId);
        var first = await SuccessAsync<AssessmentAttemptResponse>(StartRequestAsync(student, url, token, password));
        var attempt = AttemptUrl(url, first.AssessmentAttemptSqid);
        await using var db = await api.OpenDbAsync();
        await db.AssessmentAttempts.Where(a => a.AssessmentId == assessment.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(a => a.ExpiresAt, DateTime.UtcNow.AddSeconds(-1)));

        var stale = await Task.WhenAll(PostAsync(student, url + "/start", token), PostAsync(otherTab, url + "/start", otherToken));
        using var firstReply = stale[0];
        using var secondReply = stale[1];
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, stale.Select(r => r.StatusCode).Order());
        var resume = await ReadAsync(student, attempt);
        Assert.Equal("Expired", resume.Status);
        Assert.Equal(first.AssessmentAttemptSqid, resume.AssessmentAttemptSqid);
        Assert.Single(await db.AssessmentAttempts.Where(a => a.AssessmentId == assessment.Id).ToListAsync());
        await ExpectAsync(StartRequestAsync(student, url, token, null, first.AssessmentAttemptSqid), HttpStatusCode.BadRequest);
        var retake = await SuccessAsync<AssessmentAttemptResponse>(StartRequestAsync(student, url, token, password, first.AssessmentAttemptSqid));
        Assert.Equal(2, retake.AttemptNumber);
        Assert.NotEqual(first.AssessmentAttemptSqid, retake.AssessmentAttemptSqid);
    }

    [Theory]
    [InlineData("upcoming")]
    [InlineData("closed")]
    public async Task ProtectedStartsOutsideTheWindowDoNotVerifyCredentials(string reason)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, reason: reason, password: "Window test");
        using var student = await data.LoginAsync(data.Student);
        using var response = await StartRequestAsync(student, Url(assessment.ActivityId), await TokenAsync(student), "Different password");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("assessment.closed", error.GetProperty("code").GetString());
        await AssertNoAttemptAsync(assessment.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GroupedAttemptsCaptureOneDrawAndKeepItAcrossEditsAndRetakes(bool showResults)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, showResults: showResults, mixed: true, maxAttempts: 2, password: "Group test");
        await using var db = await api.OpenDbAsync();
        var groups = await AddGroupsAsync(db, assessment.Id);
        using var student = await data.LoginAsync(data.Student);
        using var otherTab = await data.LoginAsync(data.Student);
        var token = await TokenAsync(student);
        var otherToken = await TokenAsync(otherTab);
        var url = Url(assessment.ActivityId);
        for (var i = 0; i < 2; i++)
        {
            var metadata = (await student.GetFromJsonAsync<AssessmentResponse>(url))!;
            Assert.Equal(4, metadata.QuestionCount);
            Assert.Equal(10, metadata.AvailablePoints);
            Assert.Null(metadata.ParticipationUnavailableReason);
            Assert.True(metadata.PasswordRequired);
            var list = Assert.Single((await student.GetFromJsonAsync<AssessmentListResponse[]>(ListUrl))!);
            Assert.Equal(4, list.QuestionCount);
            Assert.Equal(10, list.AvailablePoints);
        }
        await ExpectAsync(PostAsync(student, url + "/start", token), HttpStatusCode.BadRequest);
        await AssertNoAttemptAsync(assessment.Id);
        var starts = await Task.WhenAll(
            SuccessAsync<AssessmentAttemptResponse>(StartRequestAsync(student, url, token, "Group test")),
            SuccessAsync<AssessmentAttemptResponse>(StartRequestAsync(otherTab, url, otherToken, "Group test")));
        Assert.Equal(starts[0].AssessmentAttemptSqid, starts[1].AssessmentAttemptSqid);
        var firstId = starts[0].AssessmentAttemptSqid;
        var attempt = AttemptUrl(url, firstId);
        var active = await ReadAsync(student, attempt);
        Assert.Equal(new[] { 2m, 2m, 3m, 3m }, active.Questions.Select(q => q.Points));
        var captured = await db.AttemptQuestions.AsNoTracking().Where(q => q.Attempt.AssessmentId == assessment.Id)
            .Include(q => q.AssessmentQuestion).OrderBy(q => q.OrderIndex).ToListAsync();
        Assert.Equal(4, captured.Select(q => q.AssessmentQuestionId).Distinct().Count());
        Assert.Equal(new long?[] { groups[0].Id, groups[0].Id, groups[1].Id, groups[1].Id },
            captured.Select(q => q.AssessmentQuestion.GroupId));
        for (var index = 0; index < captured.Count; index++)
        {
            var source = captured[index].AssessmentQuestion;
            var answer = source.QuestionType switch
            {
                QuestionType.MultipleChoice => ChoiceOne,
                QuestionType.MultipleSelect => """{"selectedOptionIds":["one","three"]}""",
                _ => JsonSerializer.Serialize(new
                {
                    text = source.QuestionData.RootElement.EnumerateObject()
                        .Single(p => p.Name.Equals("acceptedAnswers", StringComparison.OrdinalIgnoreCase)).Value[0].GetString()
                })
            };
            await ExpectAsync(PostAsync(student, AnswerUrl(attempt, active.Questions[index].AttemptQuestionSqid), token, answer), HttpStatusCode.OK);
        }
        var flagged = active.Questions[0].AttemptQuestionSqid;
        await ExpectAsync(FlagAsync(student, attempt, flagged, token, true), HttpStatusCode.OK);
        groups[0].DrawCount = 1;
        groups[0].PointsPerQuestion = 4;
        groups[0].OrderIndex = 2;
        await db.SaveChangesAsync();
        Assert.Equal(firstId, (await StartAsync(otherTab, url, otherToken)).AssessmentAttemptSqid);
        var restored = await ReadAsync(otherTab, attempt);
        Assert.Equal(active.Questions.Select(q => (q.AttemptQuestionSqid, q.Points)),
            restored.Questions.Select(q => (q.AttemptQuestionSqid, q.Points)));
        Assert.True(restored.Questions[0].IsFlagged);
        Assert.All(restored.Questions, q => Assert.NotNull(q.AnswerData));
        var final = await SuccessAsync<AssessmentAttemptDetailResponse>(PostAsync(student, attempt + "/submit", token));
        Assert.Equal(showResults ? new AssessmentAggregateResult(4, 4, 10, 10, 10) : null, final.Result);
        Assert.Empty(final.Questions);
        Assert.Equal(final.Result, (await SuccessAsync<AssessmentAttemptDetailResponse>(PostAsync(student, attempt + "/submit", token))).Result);
        var retake = await SuccessAsync<AssessmentAttemptResponse>(StartRequestAsync(student, url, token, "Group test", firstId));
        var retakeUrl = AttemptUrl(url, retake.AssessmentAttemptSqid);
        var drawnAgain = await ReadAsync(student, retakeUrl);
        Assert.Equal(new[] { 3m, 3m, 4m }, drawnAgain.Questions.Select(q => q.Points));
        var selected = await db.AttemptQuestions.Where(q => q.Attempt.AssessmentId == assessment.Id && q.Attempt.AttemptNumber == 2)
            .FirstAsync();
        await db.AssessmentQuestions.Where(q => q.Id == selected.AssessmentQuestionId)
            .ExecuteUpdateAsync(update => update.SetProperty(q => q.IsDeleted, true));
        await ExpectAsync(student.GetAsync(retakeUrl), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, retakeUrl + "/submit", token), HttpStatusCode.BadRequest);
        Assert.Equal(final.Result, (await ReadAsync(student, attempt)).Result);
    }

    [Theory]
    [InlineData("pool")]
    [InlineData("deleted candidate")]
    [InlineData("deleted group")]
    [InlineData("unassigned")]
    public async Task InvalidGroupedPoolsAreUnavailableAndDoNotConsumeAnAttempt(string problem)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, mixed: true);
        await using var db = await api.OpenDbAsync();
        var groups = await AddGroupsAsync(db, assessment.Id);
        var source = groups[0].Questions.First();
        switch (problem)
        {
            case "pool": source.QuestionType = QuestionType.Coding; groups[0].DrawCount = 1; break;
            case "deleted candidate": source.IsDeleted = true; break;
            case "deleted group": groups[0].IsDeleted = true; break;
            case "unassigned": source.GroupId = null; break;
        }
        await db.SaveChangesAsync();
        using var student = await data.LoginAsync(data.Student);
        var url = Url(assessment.ActivityId);
        Assert.NotNull((await student.GetFromJsonAsync<AssessmentResponse>(url))!.ParticipationUnavailableReason);
        await ExpectAsync(PostAsync(student, url + "/start", await TokenAsync(student)), HttpStatusCode.BadRequest);
        await AssertNoAttemptAsync(assessment.Id);
    }

    [Fact]
    public async Task GroupMembershipCannotReferenceAnotherAssessment()
    {
        await using var data = new WorkspaceData(api);
        await using var other = new WorkspaceData(api);
        var first = await SeedAsync(data);
        var second = await SeedAsync(other, mixed: true);
        await using var db = await api.OpenDbAsync();
        var groups = await AddGroupsAsync(db, second.Id);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.AssessmentQuestions
            .Where(q => q.AssessmentId == first.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(q => q.GroupId, groups[0].Id)));
    }

    private static async Task<AssessmentQuestionGroup[]> AddGroupsAsync(Backend.Persistence.Data.AppDbContext db, long assessmentId)
    {
        var questions = await db.AssessmentQuestions.Where(q => q.AssessmentId == assessmentId)
            .OrderBy(q => q.OrderIndex).ToListAsync();
        var groups = Enumerable.Range(0, 2).Select(index => new AssessmentQuestionGroup
        {
            AssessmentId = assessmentId, OrderIndex = index, DrawCount = 2, PointsPerQuestion = index + 2,
            Questions = questions.Skip(index * 2).Take(2).ToList()
        }).ToArray();
        db.AssessmentQuestionGroups.AddRange(groups);
        await db.SaveChangesAsync();
        return groups;
    }

    [Theory]
    [InlineData(false, true, 14, 17, 8.24)]
    [InlineData(true, true, 8, 10, 8)]
    [InlineData(true, false, 5, 10, 5)]
    public async Task BooleanAnswersUseSharedPersistenceAndCapturedWeights(bool grouped, bool answerFalse,
        int earned, int maximum, double score)
    {
        await using var data = new WorkspaceData(api);
        var assessment = await SeedAsync(data, mixed: true);
        await using var db = await api.OpenDbAsync();
        var sourceQuestions = await db.AssessmentQuestions.Where(q => q.AssessmentId == assessment.Id)
            .OrderBy(q => q.OrderIndex).ToListAsync();
        for (var i = 2; i < 4; i++)
        {
            sourceQuestions[i].QuestionType = QuestionType.TrueFalse;
            sourceQuestions[i].Text = i == 2 ? "True key prompt" : "False key prompt";
            sourceQuestions[i].QuestionData = JsonDocument.Parse(i == 2
                ? """{"CorrectAnswer":true}""" : """{"correctAnswer":false}""");
        }
        await db.SaveChangesAsync();
        if (grouped)
            await AddGroupsAsync(db, assessment.Id);

        using var student = await data.LoginAsync(data.Student);
        var url = Url(assessment.ActivityId);
        var token = await TokenAsync(student);
        var start = await StartAsync(student, url, token);
        var attempt = AttemptUrl(url, start.AssessmentAttemptSqid);
        var questions = (await ReadAsync(student, attempt)).Questions;
        var trueQuestion = questions.Single(q => q.Text == "True key prompt");
        var falseQuestion = questions.Single(q => q.Text == "False key prompt");
        Assert.Equal("TrueFalse", falseQuestion.QuestionType);
        Assert.Empty(falseQuestion.QuestionData.RootElement.EnumerateObject());
        Assert.Null(falseQuestion.AnswerData);
        var falseUrl = AnswerUrl(attempt, falseQuestion.AttemptQuestionSqid);
        await ExpectAsync(PostAsync(student, falseUrl, token, """{"value":"false"}"""), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, falseUrl, token, "{}"), HttpStatusCode.BadRequest);
        await ExpectAsync(PostAsync(student, AnswerUrl(attempt, trueQuestion.AttemptQuestionSqid), token,
            """{"value":true}"""), HttpStatusCode.OK);
        await ExpectAsync(PostAsync(student, AnswerUrl(attempt, questions.Single(q => q.QuestionType == "MultipleChoice").AttemptQuestionSqid),
            token, ChoiceOne), HttpStatusCode.OK);
        if (answerFalse)
        {
            var original = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, falseUrl, token, """{"value":true}"""));
            var updated = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, falseUrl, token, """{"Value":false}""", original.AnsweredAt));
            Assert.False(updated.Value);
            var replay = await SuccessAsync<SavedAttemptAnswer>(PostAsync(student, falseUrl, token, """{"value":false}""", original.AnsweredAt));
            Assert.Equal(updated, replay);
            await ExpectAsync(PostAsync(student, falseUrl, token, """{"value":true}""", original.AnsweredAt), HttpStatusCode.Conflict);
            var restored = (await ReadAsync(student, attempt)).Questions.Single(q => q.Text == "False key prompt");
            Assert.False(restored.AnswerData!.Value);
            Assert.Equal(updated.AnsweredAt, restored.AnsweredAt);
        }
        else
        {
            Assert.Null((await ReadAsync(student, attempt)).Questions.Single(q => q.Text == "False key prompt").AnswerData);
        }

        var final = await SuccessAsync<AssessmentAttemptDetailResponse>(PostAsync(student, attempt + "/submit", token));
        Assert.Empty(final.Questions);
        Assert.Equal(new AssessmentAggregateResult(answerFalse ? 3 : 2, 4, earned, maximum, (decimal)score), final.Result);
    }

    private async Task<Assessment> SeedAsync(WorkspaceData data, bool showResults = true,
        bool enrollPeer = false, string? reason = null, bool mixed = false, int maxAttempts = 1,
        string? password = null, bool separateActivity = false)
    {
        await data.SeedAsync();
        await using var db = await api.OpenDbAsync();
        var activity = separateActivity
            ? new CourseActivity
            {
                Id = 1_500_000_000L + data.SecondActivity.Id, ModuleId = data.MainModule.Id,
                Type = ActivityType.Assessment, Title = "Protected draft", OrderIndex = 90
            }
            : await db.CourseActivities.SingleAsync(a => a.Id == data.SecondActivity.Id);
        activity.Type = ActivityType.Assessment;
        var assessment = new Assessment
        {
            Id = (long)int.MaxValue + activity.Id,
            Activity = activity,
            TimeLimitMinutes = 10,
            MaxAttempts = maxAttempts,
            ShowResults = showResults,
            AvailableFrom = reason == "upcoming" ? DateTime.UtcNow.AddHours(1) : null,
            AvailableUntil = reason == "closed" ? DateTime.UtcNow.AddHours(-1) : null,
            AccessPassword = reason == "password" ? "fixture-secret" : null,
            AccessPasswordHash = AssessmentPassword.Hash(password),
            Questions = reason == "empty" ? [] : [MakeQuestion(0, 2), MakeQuestion(1, 3), MakeQuestion(2, 5)]
        };
        if (reason == "unsupported")
            assessment.Questions.Last().QuestionType = QuestionType.Coding;
        if (reason == "malformed multiple-select")
        {
            var question = assessment.Questions.Last();
            question.QuestionType = QuestionType.MultipleSelect;
            question.QuestionData = JsonDocument.Parse("""
                {"options":[{"id":"one","text":"First","isCorrect":true},{"id":"one","text":"Second"}]}
                """);
        }
        if (reason == "malformed short text")
            assessment.Questions.Last().QuestionType = QuestionType.ShortAnswer;
        if (reason == "malformed true/false")
            assessment.Questions.Last().QuestionType = QuestionType.TrueFalse;
        if (reason == "points")
            assessment.Questions.First().Points = 999;
        if (mixed)
        {
            assessment.Questions =
            [
                MakeQuestion(0, 2),
                new()
                {
                    OrderIndex = 1, Points = 3, QuestionType = QuestionType.MultipleSelect, Text = "Select all correct options",
                    QuestionData = JsonDocument.Parse("""
                        {"options":[{"id":"one","text":"First","isCorrect":true},
                        {"id":"two","text":"Second"},{"id":"three","text":"Third","isCorrect":true}]}
                        """)
                },
                MakeShortText(2, 5, """{"AcceptedAnswers":["Alpha Beta"],"IsCaseSensitive":true}"""),
                MakeShortText(3, 7, """{"acceptedAnswers":["target","alternative"],"isCaseSensitive":false}""")
            ];
        }
        db.Assessments.Add(assessment);
        if (enrollPeer)
            db.Enrollments.Add(new Enrollment { CourseId = data.Course.Id, UserId = data.Unenrolled.Id });
        await db.SaveChangesAsync();
        return assessment;
    }

    private static AssessmentQuestion MakeQuestion(int order, decimal points) => new()
    {
        QuestionType = QuestionType.MultipleChoice,
        Text = "Choose an option",
        OrderIndex = order,
        Points = points,
        QuestionData = JsonDocument.Parse("""
            {"options":[{"id":"one","text":"First","isCorrect":true},{"id":"two","text":"Second","isCorrect":false}]}
            """)
    };

    private static AssessmentQuestion MakeShortText(int order, decimal points, string data) => new()
    {
        QuestionType = QuestionType.ShortAnswer,
        Text = "Enter a short answer",
        OrderIndex = order,
        Points = points,
        QuestionData = JsonDocument.Parse(data)
    };

    private string Url(long activityId) => UrlForId(api.Encode(activityId));
    private static string UrlForId(string activityId) => ListUrl + activityId;
    private static string AttemptUrl(string url, string attemptId) => $"{url}/attempt/{attemptId}";
    private static string AnswerUrl(string url, string questionId) => $"{url}/question/{questionId}/answer";
    private static string FlagUrl(string url, string questionId) => $"{url}/question/{questionId}/flag";

    private static async Task<string> TokenAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/antiforgery/token")).GetProperty("token").GetString()!;

    private static Task<AssessmentAttemptResponse> StartAsync(HttpClient client, string url, string token) =>
        SuccessAsync<AssessmentAttemptResponse>(PostAsync(client, url + "/start", token));

    private static Task<HttpResponseMessage> StartRequestAsync(HttpClient client, string url, string token,
        string? password, string? previousAttemptSqid = null) =>
        PostJsonAsync(client, url + "/start", token, JsonSerializer.Serialize(new { password, previousAttemptSqid }));

    private static async Task<AssessmentAttemptDetailResponse> ReadAsync(HttpClient client, string url)
    {
        var body = await BodyAsync(client.GetAsync(url));
        AssertNoKeys(body);
        return JsonSerializer.Deserialize<AssessmentAttemptDetailResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private static void AssertNoKeys(string body)
    {
        Assert.DoesNotContain("isCorrect", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("correctAnswer", body.Replace("correctCount", ""), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("accessPassword", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"password\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"acceptedAnswers\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"isCaseSensitive\"", body, StringComparison.OrdinalIgnoreCase);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string? token,
        string? answer = null, DateTime? expectedAnsweredAt = null) =>
        PostJsonAsync(client, url, token, answer is null ? null :
            "{\"answerData\":" + answer + ",\"expectedAnsweredAt\":" + JsonSerializer.Serialize(expectedAnsweredAt) + "}");

    private static Task<HttpResponseMessage> FlagAsync(HttpClient client, string url, string questionId,
        string? token, bool value) =>
        PostJsonAsync(client, FlagUrl(url, questionId), token, JsonSerializer.Serialize(new { isFlagged = value }));

    private static async Task<HttpResponseMessage> PostJsonAsync(HttpClient client, string url, string? token, string? json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (token is not null) request.Headers.Add("X-CSRF-TOKEN", token);
        if (json is not null)
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    private static async Task<string> BodyAsync(Task<HttpResponseMessage> pending)
    {
        using var response = await pending;
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {body}");
        return body;
    }

    private static async Task<T> SuccessAsync<T>(Task<HttpResponseMessage> pending) =>
        JsonSerializer.Deserialize<T>(await BodyAsync(pending), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static async Task ExpectAsync(Task<HttpResponseMessage> pending, HttpStatusCode status)
    {
        using var response = await pending;
        Assert.True(response.StatusCode == status, $"Expected {status}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private async Task AssertNoAttemptAsync(long assessmentId)
    {
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.AssessmentAttempts.IgnoreQueryFilters().AnyAsync(a => a.AssessmentId == assessmentId));
    }

    private async Task AssertUnchangedAsync(long assessmentId)
    {
        await using var db = await api.OpenDbAsync();
        var attempt = await db.AssessmentAttempts.IgnoreQueryFilters().SingleAsync(a => a.AssessmentId == assessmentId);
        Assert.Equal(AssessmentAttemptStatus.InProgress, attempt.Status);
        Assert.Null(attempt.TotalScore);
        Assert.Null(attempt.SubmittedAt);
        Assert.False(await db.AttemptAnswers.IgnoreQueryFilters().AnyAsync(a => a.AttemptQuestion.AttemptId == attempt.Id));
    }
}
