using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assessments;
using Microsoft.EntityFrameworkCore;
using static Backend.Api.Tests.Integration.InstructorAssessmentManagementTests;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;
using static Backend.Api.Tests.Integration.InstructorModuleManagementTests;

namespace Backend.Api.Tests.Integration;

public sealed partial class AssessmentPublicationApiTests
{
    [Fact]
    public async Task AuthoredAssessmentParticipatesAndGradesThroughProductionApis()
    {
        const string initialPassword = "First disposable phrase!";
        const string rotatedPassword = "Second disposable phrase!";
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var outsider = await data.LoginAsync(data.Unenrolled);
        var token = await CsrfAsync(owner);
        var studentToken = await CsrfAsync(student);
        var draft = await CreateDraft(owner, token, data.MainModule.Id);
        var id = draft.Id;
        var activityId = Decode(id);
        var url = StudentUrl(id);
        var passwordUrl = url + "/password";
        async Task<bool> InList() => (await ReadAsync<AssessmentListResponse[]>(student.GetAsync("/api/assessments/")))
            .Any(row => row.ActivityInfo.Id == id);
        async Task<bool> InCourse() => (await ReadAsync<PaginatedResponse<ActivityResponse>>(
            student.GetAsync(data.ActivitiesUrl(data.MainModule)))).Data.Any(row => row.Id == id);
        async Task<ManagedAssessmentResponse> Settings(ManagedAssessmentResponse current, object changes) =>
            await ReadAsync<ManagedAssessmentResponse>(Edit(owner, token, id, changes, current.Revision));
        Task<HttpResponseMessage> Begin(string? password = null, string? previousAttemptSqid = null) =>
            JsonAsync(student, HttpMethod.Post, url + "/start", studentToken, new { password, previousAttemptSqid });
        string AttemptUrl(AssessmentAttemptResponse attempt) => url + "/attempt/" + attempt.AssessmentAttemptSqid;
        Task<HttpResponseMessage> Answer(AssessmentAttemptResponse attempt, AssessmentAttemptQuestionResponse question, object answerData) =>
            JsonAsync(student, HttpMethod.Post, AttemptUrl(attempt) + $"/question/{question.AttemptQuestionSqid}/answer", studentToken,
                new { answerData, expectedAnsweredAt = question.AnsweredAt });
        Task<HttpResponseMessage> Flag(AssessmentAttemptResponse attempt, AssessmentAttemptQuestionResponse question) =>
            JsonAsync(student, HttpMethod.Post, AttemptUrl(attempt) + $"/question/{question.AttemptQuestionSqid}/flag", studentToken, new { isFlagged = true });
        Task<HttpResponseMessage> Submit(AssessmentAttemptResponse attempt) =>
            JsonAsync(student, HttpMethod.Post, AttemptUrl(attempt) + "/submit", studentToken);

        Assert.False(await InList());
        Assert.False(await InCourse());
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.NotFound);
        await ExpectAsync(Begin(), HttpStatusCode.NotFound);

        var options = new[] { new { text = "Alpha", isCorrect = true }, new { text = "Beta", isCorrect = false } };
        object[] authored =
        [
            new { type = "MultipleChoice", prompt = "Choose one", points = 1, content = new { options } },
            new { type = "MultipleSelect", prompt = "Choose the set", points = 2, content = new { options = new[]
                { new { text = "First", isCorrect = true }, new { text = "Second", isCorrect = true }, new { text = "Extra", isCorrect = false } } } },
            new { type = "ShortAnswer", prompt = "Exact case", points = 3, content = new { acceptedAnswers = new[] { "Signal" }, isCaseSensitive = true } },
            new { type = "ShortAnswer", prompt = "Any case", points = 4, content = new { acceptedAnswers = new[] { "Beam" }, isCaseSensitive = false } },
            new { type = "TrueFalse", prompt = "Choose False", points = 5, content = new { correctAnswer = false } }
        ];
        var ids = new List<string>();
        foreach (var question in authored)
        {
            var receipt = await WriteQuestion(owner, token, draft, question);
            ids.Add(receipt.QuestionId);
            draft = draft with { Revision = receipt.Revision };
        }

        var password = await ReadAsync<AssessmentPasswordStatus>(JsonAsync(owner, HttpMethod.Post, passwordUrl, token, initialPassword));
        Assert.True(password.PasswordRequired);
        Assert.Equal(draft.Revision, (await Snapshot(owner, id)).Settings.Revision);
        var opening = DateTime.UtcNow.AddHours(1).ToString("yyyy-MM-ddTHH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        draft = await Settings(draft, new { availableFrom = opening });
        var published = await ChangePublication(owner, token, draft, true);
        Assert.True(await InList());
        Assert.True(await InCourse());
        await ExpectAsync(outsider.GetAsync(url), HttpStatusCode.NotFound);
        await AssertIssue(Begin(initialPassword), HttpStatusCode.BadRequest, "assessment.closed");
        published = await Settings(published, new { availableFrom = (string?)null });
        await AssertIssue(Begin(), HttpStatusCode.BadRequest, "assessment.password_required");
        await AssertIssue(Begin("wrong"), HttpStatusCode.BadRequest, "assessment.password_invalid");
        var first = await ReadAsync<AssessmentAttemptResponse>(Begin(initialPassword));
        Assert.Equal(TimeSpan.FromMinutes(10), first.ExpiresAt - first.StartedAt);
        var work = await ReadStudentWork(student, AttemptUrl(first));
        Assert.Equal(new[] { "MultipleChoice", "MultipleSelect", "ShortAnswer", "ShortAnswer", "TrueFalse" }, work.Questions.Select(q => q.QuestionType));
        Assert.Equal(new[] { 1m, 2m, 3m, 4m, 5m }, work.Questions.Select(q => q.Points));

        static string[] OptionIds(AssessmentAttemptQuestionResponse question) =>
            question.QuestionData.RootElement.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("id").GetString()!).ToArray();
        async Task AnswerAll(AssessmentAttemptResponse attempt, AssessmentAttemptDetailResponse questions, bool correct)
        {
            var rows = questions.Questions;
            var choices = OptionIds(rows[0]);
            var multi = OptionIds(rows[1]);
            await ExpectAsync(Answer(attempt, rows[0], new { selectedOptionId = choices[correct ? 0 : 1] }), HttpStatusCode.OK);
            await ExpectAsync(Answer(attempt, rows[1], new { selectedOptionIds = correct ? new[] { multi[1], multi[0] } : [multi[0], multi[2]] }), HttpStatusCode.OK);
            await ExpectAsync(Answer(attempt, rows[2], new { text = correct ? " Signal " : "signal" }), HttpStatusCode.OK);
            await ExpectAsync(Answer(attempt, rows[3], new { text = " BEAM " }), HttpStatusCode.OK);
            var boolean = await ReadAsync<SavedAttemptAnswer>(Answer(attempt, rows[4], new { value = !correct }));
            Assert.Equal(!correct, boolean.Value);
        }
        await AnswerAll(first, work, true);
        await ExpectAsync(Flag(first, work.Questions[4]), HttpStatusCode.OK);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, passwordUrl, token, rotatedPassword), HttpStatusCode.OK);
        var unpublished = await ChangePublication(owner, token, published, false);
        Assert.False(await InList());
        Assert.False(await InCourse());
        await ExpectAsync(Begin(), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(AttemptUrl(first)), HttpStatusCode.NotFound);
        await ExpectAsync(Flag(first, work.Questions[4]), HttpStatusCode.NotFound);
        await ExpectAsync(Answer(first, work.Questions[4], new { value = true }), HttpStatusCode.NotFound);
        await ExpectAsync(Submit(first), HttpStatusCode.NotFound);
        await AssertIssue(QuestionRequest(owner, token, unpublished, FalseQuestion), HttpStatusCode.Conflict, "assessment_question.attempt_history");
        published = await ChangePublication(owner, token, unpublished, true);
        var resumed = await ReadAsync<AssessmentAttemptResponse>(Begin());
        Assert.Equal(first.AssessmentAttemptSqid, resumed.AssessmentAttemptSqid);
        Assert.InRange((first.ExpiresAt!.Value - resumed.ExpiresAt!.Value).Duration().Ticks, 0, 9);
        var saved = await ReadStudentWork(student, AttemptUrl(resumed));
        Assert.Equal(work.Questions.Select(q => q.AttemptQuestionSqid), saved.Questions.Select(q => q.AttemptQuestionSqid));
        Assert.False(saved.Questions[4].AnswerData?.Value);
        Assert.True(saved.Questions[4].IsFlagged);
        Assert.Equal(" Signal ", saved.Questions[2].AnswerData?.Text);
        Assert.Equal(new AssessmentAggregateResult(5, 5, 15, 15, 10),
            (await ReadAsync<AssessmentAttemptDetailResponse>(Submit(first))).Result);
        unpublished = await ChangePublication(owner, token, published, false);
        await ExpectAsync(student.GetAsync(AttemptUrl(first)), HttpStatusCode.NotFound);
        published = await ChangePublication(owner, token, unpublished, true);
        Assert.Equal(15m, (await ReadStudentWork(student, AttemptUrl(first))).Result?.EarnedPoints);

        await AssertIssue(Begin(initialPassword, first.AssessmentAttemptSqid), HttpStatusCode.BadRequest, "assessment.password_invalid");
        var second = await ReadAsync<AssessmentAttemptResponse>(Begin(rotatedPassword, first.AssessmentAttemptSqid));
        await AnswerAll(second, await ReadStudentWork(student, AttemptUrl(second)), false);
        var secondResult = await ReadAsync<AssessmentAttemptDetailResponse>(Submit(second));
        Assert.Equal(new AssessmentAggregateResult(1, 5, 4, 15, 2.67m), secondResult.Result);
        published = await Settings(published, new { showResults = false });
        Assert.Null((await ReadStudentWork(student, AttemptUrl(first))).Result);
        Assert.Null(Assert.Single(await ReadAsync<AssessmentListResponse[]>(student.GetAsync("/api/assessments/"))).BestScore);
        published = await Settings(published, new { showResults = true });
        Assert.Equal(secondResult.Result, (await ReadStudentWork(student, AttemptUrl(second))).Result);
        var removed = await ReadAsync<AssessmentPasswordStatus>(JsonAsync(owner, HttpMethod.Post, passwordUrl, token, ""));
        Assert.False(removed.PasswordRequired);
        var third = await ReadAsync<AssessmentAttemptResponse>(Begin(previousAttemptSqid: second.AssessmentAttemptSqid));

        await using var db = await api.OpenDbAsync();
        var captured = await db.AttemptQuestions.AsNoTracking().Where(q => q.AttemptId == Decode(first.AssessmentAttemptSqid))
            .OrderBy(q => q.OrderIndex).Select(q => new { q.AssessmentQuestionId, q.Points, q.OrderIndex }).ToArrayAsync();
        Assert.Equal(ids, captured.Select(q => api.Encode(q.AssessmentQuestionId)));
        Assert.Equal(Enumerable.Range(0, 5), captured.Select(q => q.OrderIndex));
        Assert.Equal(new[] { 1m, 2m, 3m, 4m, 5m }, captured.Select(q => q.Points));

        // Model a deadline passing during the interruption without making the test wait ten minutes.
        unpublished = await ChangePublication(owner, token, published, false);
        var elapsed = DateTime.UtcNow.AddSeconds(-2);
        var history = db.AssessmentAttempts.Where(a => a.Id == Decode(third.AssessmentAttemptSqid));
        await history.ExecuteUpdateAsync(set => set.SetProperty(a => a.ExpiresAt, elapsed));
        await ExpectAsync(student.GetAsync(AttemptUrl(third)), HttpStatusCode.NotFound);
        Assert.Equal(AssessmentAttemptStatus.InProgress, await history.Select(a => a.Status).SingleAsync());
        published = await ChangePublication(owner, token, unpublished, true);
        var expired = await ReadStudentWork(student, AttemptUrl(third));
        Assert.Equal("Expired", expired.Status);
        Assert.Equal(expired.ExpiresAt, expired.SubmittedAt);
        await AssertIssue(Begin(previousAttemptSqid: third.AssessmentAttemptSqid), HttpStatusCode.BadRequest, "assessment.max_attempts");

        await InstructorModuleManagementTests.PublishAsync(owner, token, api.Encode(data.MainModule.Id), false);
        await ExpectAsync(student.GetAsync(url), HttpStatusCode.NotFound);
        Assert.True((await Snapshot(owner, id)).Settings.IsPublished);
        await InstructorModuleManagementTests.PublishAsync(owner, token, api.Encode(data.MainModule.Id), true);
        Assert.True(await InCourse());
        var enrollment = db.Enrollments.Where(e => e.CourseId == data.Course.Id && e.UserId == data.Student.Id);
        await enrollment.ExecuteUpdateAsync(set => set.SetProperty(e => e.IsDeleted, true));
        await ExpectAsync(student.GetAsync(AttemptUrl(first)), HttpStatusCode.NotFound);
        Assert.Equal(3, await db.AssessmentAttempts.CountAsync(a => a.Assessment.ActivityId == activityId));
    }

    private static async Task<AssessmentAttemptDetailResponse> ReadStudentWork(HttpClient student, string path)
    {
        using var response = await student.GetAsync(path);
        response.EnsureSuccessStatusCode();
        var raw = await response.Content.ReadAsStringAsync();
        foreach (var field in new[] { "correctAnswer", "isCorrect", "acceptedAnswers", "isCaseSensitive", "accessPassword", "passwordHash" })
            Assert.DoesNotContain($"\"{field}\"", raw, StringComparison.OrdinalIgnoreCase);
        return JsonSerializer.Deserialize<AssessmentAttemptDetailResponse>(raw, JsonSerializerOptions.Web)!;
    }
}
