using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
    public async Task GroupDraftsSupportRepairAndExplicitConversionWithoutResettingLocalPoints()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var other = await data.LoginAsync(data.OtherInstructor);
        var csrf = await CsrfAsync(owner);
        var item = await CreateDraft(owner, csrf, data.MainModule.Id);
        var first = await WriteQuestion(owner, csrf, item, BooleanQuestion("First local", 600, true));
        item = item with { Revision = first.Revision };
        var groupSettings = new { drawCount = 2, pointsPerQuestion = 3.25m };
        var initialRevision = item.Revision;

        await ExpectAsync(ConditionalQuestions(student, HttpMethod.Post, item, "/groups", await CsrfAsync(student), groupSettings),
            HttpStatusCode.Forbidden);
        await ExpectAsync(ConditionalQuestions(other, HttpMethod.Post, item, "/groups", await CsrfAsync(other), groupSettings),
            HttpStatusCode.NotFound);
        await ExpectAsync(ConditionalQuestions(owner, HttpMethod.Post, item, "/groups", null, groupSettings), HttpStatusCode.BadRequest);
        await AssertIssue(ConditionalQuestions(owner, HttpMethod.Post, item, "/groups", csrf, new { drawCount = 0, pointsPerQuestion = 1 }),
            HttpStatusCode.BadRequest, "assessment_group.invalid_configuration");
        await AssertIssue(ConditionalQuestions(owner, HttpMethod.Post, item, "/groups", csrf, new { drawCount = 1, pointsPerQuestion = 1.001m }),
            HttpStatusCode.BadRequest, "assessment_group.invalid_configuration");
        await AssertIssue(ConditionalQuestions(owner, HttpMethod.Post, item, "/groups/ungroup", csrf),
            HttpStatusCode.BadRequest, "assessment_group.no_groups");
        Assert.Equal(initialRevision, (await Snapshot(owner, item.Id)).Settings.Revision);

        var group = await ChangeGroup(owner, csrf, item, HttpMethod.Post, "", groupSettings);
        item = item with { Revision = group.Revision };
        var incomplete = await Snapshot(owner, item.Id);
        Assert.True(incomplete.IsGrouped);
        Assert.Null(Assert.Single(incomplete.Questions).GroupId);
        Assert.Equal(0, Assert.Single(incomplete.Groups).CandidateCount);
        await AssertIssue(Publication(owner, csrf, item, true), HttpStatusCode.BadRequest, "assessment.invalid_groups");
        await AssertIssue(ConditionalQuestions(owner, HttpMethod.Put, item with { Revision = initialRevision },
            "/groups/" + group.GroupId, csrf, groupSettings), HttpStatusCode.PreconditionFailed, "assessment_question.stale");

        var another = await CreateDraft(owner, csrf, data.MainModule.Id);
        var foreignQuestion = await WriteQuestion(owner, csrf, another, FalseQuestion);
        var foreignGroup = await ChangeGroup(owner, csrf, another with { Revision = foreignQuestion.Revision }, HttpMethod.Post, "", groupSettings);
        var membership = new { questionIds = new[] { first.QuestionId, foreignQuestion.QuestionId }, groupId = group.GroupId };
        await ExpectAsync(ConditionalQuestions(owner, HttpMethod.Put, item, "/groups/membership", csrf, membership), HttpStatusCode.NotFound);
        await ExpectAsync(ConditionalQuestions(owner, HttpMethod.Put, item, "/groups/membership", csrf,
            new { membership.questionIds }), HttpStatusCode.BadRequest);
        await ExpectAsync(ConditionalQuestions(owner, HttpMethod.Put, item, "/groups/membership", csrf,
            new { questionIds = new[] { first.QuestionId }, groupId = foreignGroup.GroupId }), HttpStatusCode.NotFound);
        Assert.Equal(item.Revision, (await Snapshot(owner, item.Id)).Settings.Revision);
        Assert.Null(Assert.Single((await Snapshot(owner, item.Id)).Questions).GroupId);

        var assigned = await ChangeGroup(owner, csrf, item, HttpMethod.Put, "/membership",
            new { questionIds = new[] { first.QuestionId }, groupId = group.GroupId });
        item = item with { Revision = assigned.Revision };
        await AssertIssue(Publication(owner, csrf, item, true), HttpStatusCode.BadRequest, "assessment.invalid_groups");
        var secondGroup = await ChangeGroup(owner, csrf, item, HttpMethod.Post, "", new { drawCount = 1, pointsPerQuestion = 4m });
        var second = await WriteQuestion(owner, csrf, item with { Revision = secondGroup.Revision },
            BooleanQuestion("Second local", 500, false, secondGroup.GroupId));
        var edited = await ChangeGroup(owner, csrf, item with { Revision = second.Revision }, HttpMethod.Put,
            "/" + group.GroupId, new { drawCount = 1, pointsPerQuestion = 3.5m });
        var complete = await Snapshot(owner, item.Id);
        Assert.Equal(2, complete.ParticipationQuestionCount);
        Assert.Equal(7.5m, complete.AvailablePoints);
        var removed = await ChangeGroup(owner, csrf, item with { Revision = edited.Revision },
            HttpMethod.Delete, "/" + secondGroup.GroupId);
        var afterRemoval = await Snapshot(owner, item.Id);
        Assert.Null(afterRemoval.Questions[1].GroupId);
        Assert.Contains(afterRemoval.Groups, row => row.Id == secondGroup.GroupId && row.IsDeleted);
        await AssertIssue(ConditionalQuestions(owner, HttpMethod.Delete, item with { Revision = removed.Revision },
            "/groups/" + group.GroupId, csrf), HttpStatusCode.Conflict, "assessment_group.last_group");

        var ungrouped = await ChangeGroup(owner, csrf, item with { Revision = removed.Revision }, HttpMethod.Post, "/ungroup");
        var after = await Snapshot(owner, item.Id);
        Assert.False(after.IsGrouped);
        Assert.All(after.Groups, row => Assert.True(row.IsDeleted));
        Assert.All(after.Questions, row => Assert.Null(row.GroupId));
        Assert.Equal(new[] { first.QuestionId, second.QuestionId }, after.Questions.Select(row => row.Id));
        Assert.Equal(new[] { "First local", "Second local" }, after.Questions.Select(row => row.Prompt));
        Assert.Equal(new[] { 600m, 500m }, after.Questions.Select(row => row.Points));
        Assert.Equal(new[] { 0, 1 }, after.Questions.Select(row => row.OrderIndex));
        item = item with { Revision = ungrouped.Revision };
        await AssertIssue(Publication(owner, csrf, item, true), HttpStatusCode.BadRequest, "assessment.unsupported_points");
        var repaired = await ReadAsync<AssessmentQuestionMutationResponse>(ConditionalQuestions(owner, HttpMethod.Put,
            item, "/" + first.QuestionId, csrf, BooleanQuestion("First local", 550, true)));
        Assert.Null((await Snapshot(owner, item.Id)).AvailablePoints);
        repaired = await ReadAsync<AssessmentQuestionMutationResponse>(ConditionalQuestions(owner, HttpMethod.Put,
            item with { Revision = repaired.Revision }, "/" + second.QuestionId, csrf, BooleanQuestion("Second local", 350, false)));
        Assert.Equal(900m, (await Snapshot(owner, item.Id)).AvailablePoints);
        Assert.True((await ChangePublication(owner, csrf, item with { Revision = repaired.Revision }, true)).IsPublished);
    }

    [Fact]
    public async Task NewlyAuthoredGroupsPublishAndCaptureStableGradedDrawsAndFreezeAllNewWrites()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var studentCsrf = await CsrfAsync(student);
        const string banks = "/api/question-bank/instructor";
        var bank = await ReadAsync<ManagedQuestionBank>(JsonAsync(owner, HttpMethod.Post, banks, csrf,
            new { courseId = api.Encode(data.Course.Id), name = "Grouped candidates" }));
        var ids = new List<string>();
        for (var i = 1; i <= 3; i++)
        {
            var question = await ReadAsync<ManagedBankQuestion>(JsonAsync(owner, HttpMethod.Post, $"{banks}/{bank.Id}/questions",
                csrf, new { type = "TrueFalse", prompt = $"Bank candidate {i}", content = new { correctAnswer = false } }));
            ids.Add(question.Id);
        }

        var item = await CreateDraft(owner, csrf, data.MainModule.Id);
        var first = await ChangeGroup(owner, csrf, item, HttpMethod.Post, "", new { drawCount = 2, pointsPerQuestion = 2.5m });
        var second = await ChangeGroup(owner, csrf, item with { Revision = first.Revision }, HttpMethod.Post, "",
            new { drawCount = 1, pointsPerQuestion = 4m });
        item = item with { Revision = second.Revision };
        var copyRequest = new { bankId = bank.Id, questionIds = ids, points = 1m, groupId = first.GroupId };
        var copies = await ReadAsync<AssessmentQuestionCopyResponse>(ConditionalQuestions(owner, HttpMethod.Post, item, "/copy", csrf, copyRequest));
        item = item with { Revision = copies.Revision };
        await AssertIssue(ConditionalQuestions(owner, HttpMethod.Post, item, "/copy", csrf,
            new { copyRequest.bankId, copyRequest.questionIds, copyRequest.points, groupId = second.GroupId }),
            HttpStatusCode.Conflict, "assessment_question.already_copied");
        foreach (var prompt in new[] { "Direct candidate A", "Direct candidate B" })
        {
            var direct = await WriteQuestion(owner, csrf, item, BooleanQuestion(prompt, 10, true, second.GroupId));
            item = item with { Revision = direct.Revision };
        }
        var ordered = await ChangeGroup(owner, csrf, item, HttpMethod.Post, "/reorder",
            new { groupId = second.GroupId, neighborId = first.GroupId });
        item = item with { Revision = ordered.Revision };
        var plan = await Snapshot(owner, item.Id);
        Assert.Equal(new[] { second.GroupId, first.GroupId }, plan.Groups.Select(group => group.Id));
        Assert.Equal(new[] { 2, 3 }, plan.Groups.Select(group => group.CandidateCount));
        Assert.Equal(5, plan.LiveQuestionCount);
        Assert.Equal(3, plan.ParticipationQuestionCount);
        Assert.Equal(9m, plan.AvailablePoints);
        item = await ChangePublication(owner, csrf, item, true);

        var started = await ReadAsync<AssessmentAttemptResponse>(Start(student, studentCsrf, item.Id));
        var attemptUrl = $"{StudentUrl(item.Id)}/attempt/{started.AssessmentAttemptSqid}";
        using var response = await student.GetAsync(attemptUrl);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("correctAnswer", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("isCorrect", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("acceptedAnswers", body, StringComparison.OrdinalIgnoreCase);
        var attempt = JsonSerializer.Deserialize<AssessmentAttemptDetailResponse>(body, JsonSerializerOptions.Web)!;
        Assert.Equal(new[] { 4m, 2.5m, 2.5m }, attempt.Questions.Select(q => q.Points));
        Assert.Equal(3, attempt.Questions.Select(q => q.Text).Distinct().Count());
        Assert.StartsWith("Direct candidate", attempt.Questions[0].Text);
        Assert.All(attempt.Questions.Skip(1), row => Assert.StartsWith("Bank candidate", row.Text));
        var resumed = await ReadAsync<AssessmentAttemptDetailResponse>(student.GetAsync(attemptUrl));
        Assert.Equal(attempt.Questions.Select(q => q.AttemptQuestionSqid), resumed.Questions.Select(q => q.AttemptQuestionSqid));
        foreach (var question in resumed.Questions)
            await ExpectAsync(JsonAsync(student, HttpMethod.Post, $"{attemptUrl}/question/{question.AttemptQuestionSqid}/answer", studentCsrf,
                new { answerData = new { value = false }, expectedAnsweredAt = (DateTime?)null }), HttpStatusCode.OK);
        var graded = await ReadAsync<AssessmentAttemptDetailResponse>(JsonAsync(student, HttpMethod.Post, attemptUrl + "/submit", studentCsrf));
        Assert.Equal(new AssessmentAggregateResult(2, 3, 5m, 9m, 5.56m), graded.Result);
        Assert.Equal(graded.Result, (await ReadAsync<AssessmentAttemptDetailResponse>(student.GetAsync(attemptUrl))).Result);
        await AssertIssue(ConditionalQuestions(owner, HttpMethod.Post, item, "/copy", csrf, copyRequest),
            HttpStatusCode.Conflict, "assessment_question.published");

        item = await ChangePublication(owner, csrf, item, false);
        await using var db = await api.OpenDbAsync();
        var attemptId = Decode(started.AssessmentAttemptSqid);
        var capture = await db.AttemptQuestions.Where(q => q.AttemptId == attemptId).OrderBy(q => q.OrderIndex).ToListAsync();
        Assert.Equal(3, capture.Select(q => q.AssessmentQuestionId).Distinct().Count());
        Assert.Equal(new[] { 4m, 2.5m, 2.5m }, capture.Select(q => q.Points));
        await db.AssessmentAttempts.Where(row => row.Id == attemptId).ExecuteUpdateAsync(set => set.SetProperty(row => row.IsDeleted, true));
        var frozen = await Snapshot(owner, item.Id);
        Assert.Equal(new[] { "attemptHistory" }, frozen.ReadOnlyReasons);
        foreach (var (method, suffix, payload) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Post, "/copy", copyRequest),
            (HttpMethod.Post, "/groups", new { drawCount = 1, pointsPerQuestion = 1 }),
            (HttpMethod.Put, "/groups/" + first.GroupId, new { drawCount = 1, pointsPerQuestion = 5 }),
            (HttpMethod.Delete, "/groups/" + first.GroupId, null),
            (HttpMethod.Post, "/groups/reorder", new { groupId = first.GroupId, neighborId = second.GroupId }),
            (HttpMethod.Put, "/groups/membership", new { questionIds = copies.QuestionIds, groupId = second.GroupId }),
            (HttpMethod.Post, "/groups/ungroup", null)
        })
            await AssertIssue(ConditionalQuestions(owner, method, item, suffix, csrf, payload),
                HttpStatusCode.Conflict, "assessment_question.attempt_history");
        Assert.Equal(item.Revision, (await Snapshot(owner, item.Id)).Settings.Revision);
    }

    [Fact]
    public async Task StudentStartWaitsForGroupMutationAndThenReadsTheCommittedDraft()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var studentCsrf = await CsrfAsync(student);
        var item = await CreateDraft(owner, csrf, data.MainModule.Id);
        var id = Decode(item.Id);
        await using var db = await api.OpenDbAsync();
        await using var rowLock = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM course_activities WHERE id = {id} FOR UPDATE");
        var group = ChangeGroup(owner, csrf, item, HttpMethod.Post, "", new { drawCount = 1, pointsPerQuestion = 1 });
        Task<HttpResponseMessage>? start = null;
        try
        {
            await Observe(id, "ExclusiveLock", true);
            start = Start(student, studentCsrf, item.Id);
            await Observe(id, "ShareLock", false);
            Assert.False(start.IsCompleted);
            Assert.False(group.IsCompleted);
        }
        finally
        {
            await rowLock.RollbackAsync();
            await group.WaitAsync(Wait);
            if (start is not null)
                await ExpectAsync(start.WaitAsync(Wait), HttpStatusCode.NotFound);
        }
        var snapshot = await Snapshot(owner, item.Id);
        Assert.Equal((await group).Revision, snapshot.Settings.Revision);
        Assert.Single(snapshot.Groups);
        Assert.False(await db.AssessmentAttempts.AnyAsync(row => row.Assessment.ActivityId == id));
    }

    private static object BooleanQuestion(string prompt, decimal points, bool key, string? groupId = null) =>
        new { type = "TrueFalse", prompt, points, content = new { correctAnswer = key }, groupId };

    private static Task<AssessmentGroupMutationResponse> ChangeGroup(HttpClient owner, string csrf,
        ManagedAssessmentResponse item, HttpMethod method, string suffix, object? body = null) =>
        ReadAsync<AssessmentGroupMutationResponse>(ConditionalQuestions(owner, method, item, "/groups" + suffix, csrf, body));

    private static async Task<HttpResponseMessage> ConditionalQuestions(HttpClient caller, HttpMethod method,
        ManagedAssessmentResponse item, string suffix, string? csrf, object? body = null)
    {
        using var request = new HttpRequestMessage(method, Detail(item.Id) + "/questions" + suffix);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        request.Headers.Add("X-Assessment-Revision", item.Revision);
        return await caller.SendAsync(request);
    }
}
