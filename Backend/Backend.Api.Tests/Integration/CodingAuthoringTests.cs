using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Api.Services.Content;
using Backend.Api.Services.Submissions;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Judge;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Backend.Api.Tests.Integration.InstructorCourseManagementTests;
using static Backend.Api.Tests.Integration.InstructorModuleManagementTests;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class CodingAuthoringTests(WorkspaceApiFactory api)
{
    private const string Root = "/api/coding-problems/instructor";
    private static CodingCaseInput Visible => new(null, "", " visible \n", true);
    private static CodingCaseInput Hidden => new(null, "hidden marker", "", false);

    [Fact]
    public async Task CreateIsOwnerScopedAtomicRecoverableAndCountedWithLiveCodingOnly()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var module = api.Encode(data.MainModule.Id);
        var create = $"/api/module/instructor/{module}/coding-problems";
        var recover = $"/api/module/instructor/{module}/coding-problem-creations/";
        var modules = $"/api/course/instructor/{api.Encode(data.Course.Id)}/modules";
        var request = Draft();
        await using (var db = await api.OpenDbAsync())
        {
            db.CourseActivities.Add(new() { ModuleId = data.MainModule.Id, Type = ActivityType.Problem, OrderIndex = 30, Title = "Placeholder" });
            await db.SaveChangesAsync();
        }

        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, create, null, request), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(other, HttpMethod.Post, create, await CsrfAsync(other), request), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(Root), HttpStatusCode.Forbidden);
        var rows = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => ReadAsync<ManagedCodingProblem>(
            JsonAsync(owner, HttpMethod.Post, create, csrf, request))));
        Assert.Equal(rows[0].Id, rows[1].Id);
        Assert.False(rows[0].IsPublished);
        Assert.Equal("Python 3", Assert.Single(rows[0].Profiles).Name);
        Assert.Equal((1000, 128), (rows[0].TimeLimitMs, rows[0].MemoryLimitMb));
        var recovered = await ReadAsync<JsonElement>(owner.GetAsync(recover + request.CreationOperationId));
        Assert.Equal(rows[0].Id, recovered.GetProperty("problem").GetProperty("id").GetString());
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, create, csrf, request with { Title = "Changed" }), HttpStatusCode.Conflict);
        await ExpectAsync(other.GetAsync(Root + "/" + rows[0].Id), HttpStatusCode.NotFound);
        Assert.Empty((await ReadAsync<PaginatedResponse<CodingProblemSummary>>(other.GetAsync(Root))).Data);
        Assert.Equal(rows[0].Id, Assert.Single((await ReadAsync<PaginatedResponse<CodingProblemSummary>>(
            owner.GetAsync(Root + "?pageSize=1"))).Data).Id);

        var activities = await ReadAsync<PaginatedResponse<InstructorActivityResponse>>(
            owner.GetAsync($"/api/module/instructor/{module}/activities"));
        Assert.Equal(rows[0].Id, Assert.Single(activities.Data, item => item.Type == ActivityType.Problem).Id);
        Assert.Equal(31, activities.Data[^1].OrderIndex);
        var moduleRows = await ReadAsync<PaginatedResponse<ManagedModuleResponse>>(owner.GetAsync(modules));
        Assert.Equal(activities.MaxCount, Assert.Single(moduleRows.Data, item => item.Id == module).ActivityCount);
    }

    [Fact]
    public async Task CasesSaveAtomicallyAndPublicationPreservesLegacyResultAndRetainedFreeze()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var initial = await Create(owner, csrf, data);
        var url = Root + "/" + initial.Id;
        var text = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Put, url, csrf,
            new CodingDraftRequest(null, "Edited problem", "# Edited", "Use stdin", "Hard", initial.Revision)));
        Assert.Equal(("Edited problem", "# Edited", "Use stdin", "Hard"), (text.Title, text.Statement, text.Constraints, text.Difficulty));
        Assert.NotEqual(text.Revision, initial.Revision);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, url + "/set-publish", csrf,
            new CodingPublicationRequest(true, text.Revision)), HttpStatusCode.BadRequest);
        var cases = await Save(owner, csrf, text, Visible, Hidden, new(null, "removed", "", false));
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url, csrf, Draft() with
        {
            CreationOperationId = null, ExpectedRevision = initial.Revision
        }), HttpStatusCode.PreconditionFailed);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url + "/test-cases", csrf, new CodingCasesRequest(cases.Revision,
            [Hidden with { Id = cases.Cases[0].Id }, Visible with { Id = cases.Cases[0].Id }])), HttpStatusCode.BadRequest);
        var unchanged = await ReadAsync<ManagedCodingProblem>(owner.GetAsync(url));
        Assert.Equal(cases.Revision, unchanged.Revision);
        Assert.Equal(cases.Cases, unchanged.Cases);
        var reordered = await Save(owner, csrf, cases,
            Hidden with { Id = cases.Cases[1].Id }, Visible with { Id = cases.Cases[0].Id });
        Assert.Equal(new[] { cases.Cases[1].Id, cases.Cases[0].Id }, reordered.Cases.Select(test => test.Id));

        var published = await Publish(owner, csrf, reordered, true);
        var studentDetail = "/api/coding-problems/" + published.Id;
        var visible = Assert.Single((await ReadAsync<CodingProblemResponse>(student.GetAsync(studentDetail))).Examples);
        Assert.Equal(" visible \n", visible.ExpectedOutput);
        using var sub = await JsonAsync(student, HttpMethod.Post, "/api/coding-submissions/" + published.Id,
            await CsrfAsync(student), new ProblemSubmissionRequest(published.Profiles[0].Id, "print(1)"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, sub.StatusCode);

        await using var db = await api.OpenDbAsync();
        var activityId = Assert.Single(api.Sqids.Decode(published.Id));
        var problemId = await db.CodingProblems.Where(problem => problem.ActivityId == activityId).Select(problem => problem.Id).SingleAsync();
        Assert.False(await db.ProblemSubmissions.AnyAsync(row => row.ProblemId == problemId));
        var deleted = Assert.Single(await db.ProblemTestCases.IgnoreQueryFilters().Where(test => test.ProblemId == problemId && test.IsDeleted).ToListAsync());
        Assert.Equal(cases.Cases[2].Id, api.Encode(deleted.Id));
        var submission = new ProblemSubmission
        {
            ProblemId = problemId, ProfileId = Assert.Single(api.Sqids.Decode(published.Profiles[0].Id)),
            UserId = data.Student.Id, SubmittedCode = "print(1)", Status = SubmissionStatus.Accepted
        };
        db.ProblemSubmissions.Add(submission);
        await db.SaveChangesAsync();
        var receipt = $"/api/coding-submissions/{published.Id}/{api.Encode(submission.Id)}";
        var before = await ReadAsync<JsonElement>(student.GetAsync(receipt));

        var withdrawn = await Publish(owner, csrf, published, false);
        await ExpectAsync(student.GetAsync(studentDetail), HttpStatusCode.NotFound);
        await ExpectAsync(student.GetAsync(receipt), HttpStatusCode.NotFound);
        // Soft deletion does not lift the authoring freeze.
        await db.ProblemSubmissions.Where(row => row.Id == submission.Id).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsDeleted, true));
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url + "/test-cases", csrf, new CodingCasesRequest(withdrawn.Revision, [])), HttpStatusCode.Conflict);
        await db.ProblemSubmissions.IgnoreQueryFilters().Where(row => row.Id == submission.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsDeleted, false));
        await Publish(owner, csrf, withdrawn, true);
        Assert.Equal(before.GetRawText(), (await ReadAsync<JsonElement>(student.GetAsync(receipt))).GetRawText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdmissionAndWithdrawalHonorBothLockOrders(bool admissionFirst)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var published = await Publish(owner, csrf, await Save(owner, csrf, await Create(owner, csrf, data), Visible, Hidden), true);
        var activityId = Assert.Single(api.Sqids.Decode(published.Id));
        var profileId = Assert.Single(api.Sqids.Decode(published.Profiles[0].Id));
        var studentHttp = new HttpContextAccessor { HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, data.Student.Id.ToString())]))
        } };
        var admissions = new ProblemSubmissionService(api.DbFactory, new CurrentUserService(studentHttp), api.Sqids);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        await using var gate = await api.OpenDbAsync();
        await using var tx = await gate.Database.BeginTransactionAsync(ct);
        if (admissionFirst)
        {
            await gate.Database.ExecuteSqlRawAsync("LOCK TABLE problem_submissions IN SHARE MODE", ct);
            var admitted = admissions.AdmitAsync(activityId, profileId, "print(1)", ct);
            await WaitForBlockedLock(gate, "relation", ct);
            var withdrawal = Publish(owner, csrf, published, false);
            await WaitForAdvisoryWaiter(gate, activityId, ct);
            await tx.CommitAsync(ct);
            Assert.True((await admitted).IsSuccess);
            var after = await withdrawal;
            Assert.False(after.IsPublished);
            Assert.True(after.HasRetainedSubmissions);
            await ExpectAsync(JsonAsync(owner, HttpMethod.Put, Root + "/" + published.Id + "/test-cases", csrf,
                new CodingCasesRequest(after.Revision, [])), HttpStatusCode.Conflict);
            return;
        }

        await CodingProblemLock.AcquireAsync(gate, activityId, shared: false, ct);
        var admission = admissions.AdmitAsync(activityId, profileId, "print(1)", ct);
        await WaitForBlockedLock(gate, "advisory", ct);
        await gate.CourseActivities.Where(row => row.Id == activityId).ExecuteUpdateAsync(
            setters => setters.SetProperty(row => row.IsPublished, false), ct);
        await tx.CommitAsync(ct);
        Assert.Equal(ProblemSubmissionService.NotFoundCode, (await admission).Error?.Code);
    }

    [Fact]
    public async Task StudentDetailUsesPublicationAndExamplesFromOneSnapshot()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var published = await Publish(owner, csrf, await Save(owner, csrf, await Create(owner, csrf, data), Visible, Hidden), true);
        await using var gate = await api.OpenDbAsync();
        await using var tx = await gate.Database.BeginTransactionAsync(ct);
        await gate.Database.ExecuteSqlRawAsync("LOCK TABLE problem_test_cases IN ACCESS EXCLUSIVE MODE", ct);
        var detail = ReadAsync<CodingProblemResponse>(student.GetAsync("/api/coding-problems/" + published.Id, ct));
        await WaitForBlockedLock(gate, "relation", ct);
        var activityId = Assert.Single(api.Sqids.Decode(published.Id));
        var hiddenId = Assert.Single(api.Sqids.Decode(Assert.Single(published.Cases, row => !row.IsVisible).Id));
        await gate.CourseActivities.Where(row => row.Id == activityId).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsPublished, false), ct);
        await gate.ProblemTestCases.Where(row => row.Id == hiddenId).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsVisible, true), ct);
        await tx.CommitAsync(ct);
        Assert.Equal(Visible.ExpectedOutput, Assert.Single((await detail).Examples).ExpectedOutput);
        await ExpectAsync(student.GetAsync("/api/coding-problems/" + published.Id), HttpStatusCode.NotFound);
    }

    private static async Task WaitForBlockedLock(AppDbContext gate, string kind, CancellationToken ct)
    {
        while (!await gate.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM pg_locks AS waiting
                WHERE waiting.locktype = {kind} AND NOT waiting.granted
                  AND pg_backend_pid() = ANY(pg_blocking_pids(waiting.pid))
            ) AS "Value"
            """).SingleAsync(ct))
            await Task.Delay(25, ct);
    }

    private static async Task WaitForAdvisoryWaiter(AppDbContext gate, long activityId, CancellationToken ct)
    {
        var key = FormattableString.Invariant($"vp-lms:coding-problem:{activityId}");
        while (!await gate.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM pg_locks AS waiting
                WHERE waiting.locktype = 'advisory' AND NOT waiting.granted
                  AND waiting.objsubid = 1 AND waiting.mode = 'ExclusiveLock'
                  AND ((waiting.classid::bigint << 32) | waiting.objid::bigint) = hashtextextended({key}, 0)
            ) AS "Value"
            """).SingleAsync(ct))
            await Task.Delay(25, ct);
    }

    private static CodingDraftRequest Draft() => new(Guid.NewGuid(), "Authored Python", "Print a value.", null, "Easy", null);

    private Task<ManagedCodingProblem> Create(HttpClient owner, string csrf, WorkspaceData data) =>
        ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Post,
            $"/api/module/instructor/{api.Encode(data.MainModule.Id)}/coding-problems", csrf, Draft()));

    private static Task<ManagedCodingProblem> Save(HttpClient owner, string csrf, ManagedCodingProblem problem, params CodingCaseInput[] cases) =>
        ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Put, Root + "/" + problem.Id + "/test-cases", csrf,
            new CodingCasesRequest(problem.Revision, cases)));

    private static Task<ManagedCodingProblem> Publish(HttpClient owner, string csrf, ManagedCodingProblem problem, bool publish) =>
        ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Post, Root + "/" + problem.Id + "/set-publish", csrf,
            new CodingPublicationRequest(publish, problem.Revision)));
}
