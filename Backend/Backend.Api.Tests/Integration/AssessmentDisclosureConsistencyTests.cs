using System.Data.Common;
using System.Net;
using System.Text.Json;
using Backend.Api.Core.Types;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Backend.Api.Tests.Integration.InstructorAssessmentManagementTests;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;
using static Backend.Api.Tests.Integration.InstructorModuleManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class AssessmentDisclosureConsistencyTests(WorkspaceApiFactory api)
{
    [Fact]
    public async Task ListCannotMixVisibleSettingsWithANewerHiddenScore()
    {
        var pause = new CommandPause("FROM assessment_attempts AS");
        await using var host = api.WithCommandInterceptor(pause);
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var listClient = await SignInAsync(host, data);
        var (id, attempt, studentToken) = await PrepareAttemptAsync(data, student);
        var ownerToken = await CsrfAsync(owner);

        var list = listClient.GetAsync("/api/assessments/");
        try
        {
            await pause.WaitUntilReachedAsync();
            await SetVisibilityAsync(owner, ownerToken, id, false);
            var finalized = await ReadAsync<AssessmentAttemptDetailResponse>(JsonAsync(student, HttpMethod.Post, attempt + "/submit", studentToken));
            Assert.Null(finalized.Result);
        }
        finally
        {
            pause.Release();
        }

        await AssertHiddenScoresAsync(list);
        await AssertHiddenScoresAsync(student.GetAsync("/api/assessments/"));
        await SetVisibilityAsync(owner, ownerToken, id, true);
        var visible = Assert.Single(await ReadAsync<AssessmentListResponse[]>(student.GetAsync("/api/assessments/")));
        Assert.Equal(2.5m, visible.BestScore);
        Assert.Equal(2.5m, visible.BestMaxScore);
    }

    [Fact]
    public async Task SubmitDoesNotUseVisibilityReadBeforeGradingCommitted()
    {
        var pause = new CommandPause("UPDATE assessment_attempts");
        await using var host = api.WithCommandInterceptor(pause);
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var submitClient = await SignInAsync(host, data);
        var (id, attempt, _) = await PrepareAttemptAsync(data, student);
        var ownerToken = await CsrfAsync(owner);
        var submitToken = await CsrfAsync(submitClient);

        var submit = ReadAsync<AssessmentAttemptDetailResponse>(JsonAsync(submitClient, HttpMethod.Post, attempt + "/submit", submitToken));
        try
        {
            await pause.WaitUntilReachedAsync();
            await SetVisibilityAsync(owner, ownerToken, id, false);
        }
        finally
        {
            pause.Release();
        }

        Assert.Null((await submit).Result);
        Assert.Null((await ReadAsync<AssessmentAttemptDetailResponse>(student.GetAsync(attempt))).Result);
        await SetVisibilityAsync(owner, ownerToken, id, true);
        Assert.Equal(new AssessmentAggregateResult(1, 1, 2.5m, 2.5m, 10),
            (await ReadAsync<AssessmentAttemptDetailResponse>(student.GetAsync(attempt))).Result);
    }

    private Task<HttpClient> SignInAsync(WebApplicationFactory<Program> host, WorkspaceData data) =>
        api.LoginAsync(data.Student.Email, WorkspaceData.Password, host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        }));

    private async Task<(string Id, string Attempt, string Token)> PrepareAttemptAsync(WorkspaceData data, HttpClient student)
    {
        var assessment = await SeedPublishedAsync(api, data, 30);
        var id = api.Encode(assessment.ActivityId);
        var token = await CsrfAsync(student);
        var started = await ReadAsync<AssessmentAttemptResponse>(Start(student, token, id));
        var attempt = $"{StudentUrl(id)}/attempt/{started.AssessmentAttemptSqid}";
        var active = await ReadAsync<AssessmentAttemptDetailResponse>(student.GetAsync(attempt));
        var question = Assert.Single(active.Questions);
        await ExpectAsync(JsonAsync(student, HttpMethod.Post, $"{attempt}/question/{question.AttemptQuestionSqid}/answer", token,
            new { answerData = new { value = false } }), HttpStatusCode.OK);
        return (id, attempt, token);
    }

    private static async Task SetVisibilityAsync(HttpClient owner, string token, string id, bool visible)
    {
        var current = await ReadAsync<ManagedAssessmentResponse>(owner.GetAsync(Detail(id)));
        var saved = await ReadAsync<ManagedAssessmentResponse>(Edit(owner, token, id, new { showResults = visible }, current.Revision));
        Assert.Equal(visible, saved.ShowResults);
    }

    private static async Task AssertHiddenScoresAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var row = Assert.Single(json.RootElement.EnumerateArray());
        Assert.False(row.TryGetProperty("bestScore", out _));
        Assert.False(row.TryGetProperty("bestMaxScore", out _));
    }

    private sealed class CommandPause(string sqlFragment) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task WaitUntilReachedAsync() => reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
        internal void Release() => released.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(sqlFragment, StringComparison.Ordinal) && reached.TrySetResult())
                await released.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
}
