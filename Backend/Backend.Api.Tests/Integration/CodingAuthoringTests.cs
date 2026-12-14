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
using Backend.Persistence.Judge;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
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
        Assert.Equal(rows[0].Id, (await ReadAsync<ManagedCodingProblem>(
            JsonAsync(owner, HttpMethod.Post, create, csrf, request with { Languages = ["Python"] }))).Id);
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
    public async Task NativeLanguagesUseTrustedProfilesAndAuthorizedCompilationFeedback()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var student = await data.LoginAsync(data.Student);
        using var other = await data.LoginAsync(data.Unenrolled);
        var csrf = await CsrfAsync(owner);
        var create = $"/api/module/instructor/{api.Encode(data.MainModule.Id)}/coding-problems";
        var request = Draft() with { Languages = ["Cpp", "Python", "C"] };
        foreach (var invalid in new string?[][] { [], ["C", "C"], ["Java"], [null] })
            await ExpectAsync(JsonAsync(owner, HttpMethod.Post, create, csrf, request with { Languages = invalid }),
                HttpStatusCode.BadRequest);
        var created = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Post, create, csrf, request));
        var retry = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Post, create, csrf,
            request with { Languages = ["C", "Cpp", "Python"] }));
        Assert.Equal(created.Id, retry.Id);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Post, create, csrf, request with { Languages = null }),
            HttpStatusCode.Conflict);
        var path = Root + "/" + created.Id;
        var edit = request with { CreationOperationId = null, ExpectedRevision = created.Revision, Languages = ["Cpp", "C"] };
        var changed = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Put, path, csrf, edit));
        Assert.Equal(new[] { "C", "Cpp" }, changed.Profiles.Select(profile => profile.Language));
        Assert.Equal(created.Profiles[0].Id, changed.Profiles[0].Id);
        var published = await Publish(owner, csrf, await Save(owner, csrf, changed, Visible, Hidden), true);
        var detail = await ReadAsync<CodingProblemResponse>(student.GetAsync("/api/coding-problems/" + published.Id));
        Assert.Equal(published.Profiles, detail.CompilerProfiles);
        Assert.False(detail.ExecutionEnabled);
        var studentCsrf = await CsrfAsync(student);
        var profile = published.Profiles[0];
        var submit = "/api/coding-submissions/" + published.Id;
        await ExpectAsync(JsonAsync(student, HttpMethod.Post, submit, null,
            new ProblemSubmissionRequest(profile.Id, "int main(void) { return 0; }")), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(student, HttpMethod.Post, submit, studentCsrf,
            new ProblemSubmissionRequest(profile.Id, "int main(void) { return 0; }")), HttpStatusCode.ServiceUnavailable);
        var second = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Post, create, csrf,
            Draft() with { Languages = ["C"] }));
        await ExpectAsync(JsonAsync(student, HttpMethod.Post, submit, studentCsrf,
            new ProblemSubmissionRequest(second.Profiles[0].Id, "int main(void) { return 0; }")), HttpStatusCode.BadRequest);

        var activityId = Assert.Single(api.Sqids.Decode(published.Id));
        var profileId = Assert.Single(api.Sqids.Decode(profile.Id));
        await using var db = await api.OpenDbAsync();
        db.Enrollments.Add(new() { CourseId = data.Course.Id, UserId = data.Unenrolled.Id });
        await db.SaveChangesAsync();
        var problemId = await db.CodingProblems.Where(problem => problem.ActivityId == activityId)
            .Select(problem => problem.Id).SingleAsync();
        Assert.False(await db.ProblemSubmissions.AnyAsync(row => row.ProblemId == problemId));
        var identity = new HttpContextAccessor { HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, data.Student.Id.ToString())]))
        } };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["JudgeIntegration:NativeEnabled"] = "true" }).Build();
        var admissions = new ProblemSubmissionService(api.DbFactory, new CurrentUserService(identity), api.Sqids, configuration: configuration);
        var admitted = Assert.IsType<Backend.Persistence.Judge.JudgeAdmission>(
            (await admissions.AdmitAsync(activityId, profileId, "int main(void) { return typo; }", default)).Value);
        var lifecycle = new Backend.Persistence.Judge.ProblemSubmissionLifecycle(api.DbFactory);
        Assert.NotNull(await lifecycle.ClaimAsync(admitted.SubmissionId, admitted.DispatchToken, default));
        Assert.True(await lifecycle.FinalizeAsync(admitted.SubmissionId, admitted.DispatchToken,
            SubmissionStatus.CompilationError, [], default, "error: typo\u001b"));
        var receipt = submit + "/" + api.Encode(admitted.SubmissionId);
        var result = await ReadAsync<ProblemSubmissionResponse>(student.GetAsync(receipt));
        Assert.Equal("CompilationError", result.Status);
        Assert.Equal(profile, result.CompilerProfile);
        Assert.Equal("error: typo", result.Diagnostic);
        Assert.Equal("Unevaluated", Assert.Single(result.HiddenResults).Outcome);
        await ExpectAsync(other.GetAsync(receipt), HttpStatusCode.NotFound);
        var legacy = new ProblemSubmission
        {
            ProblemId = problemId, ProfileId = profileId, UserId = data.Student.Id,
            SubmittedCode = "legacy source", Status = SubmissionStatus.CompilationError, CompileError = "private legacy detail"
        };
        db.ProblemSubmissions.Add(legacy);
        await db.SaveChangesAsync();
        Assert.Equal("The program could not be compiled.", (await ReadAsync<ProblemSubmissionResponse>(
            student.GetAsync(submit + "/" + api.Encode(legacy.Id)))).Diagnostic);
        var withdrawn = await Publish(owner, csrf, published, false);
        await db.ProblemSubmissions.Where(row => row.Id == admitted.SubmissionId).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.IsDeleted, true));
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, path, csrf, edit with
        {
            ExpectedRevision = withdrawn.Revision, Languages = ["Python"]
        }), HttpStatusCode.Conflict);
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
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AdmissionAndWithdrawalHonorBothLockOrders(bool admissionFirst, bool native)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var drafted = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Post,
            $"/api/module/instructor/{api.Encode(data.MainModule.Id)}/coding-problems", csrf,
            Draft() with { Languages = native ? ["C"] : null }));
        var published = await Publish(owner, csrf, await Save(owner, csrf, drafted, Visible, Hidden), true);
        var activityId = Assert.Single(api.Sqids.Decode(published.Id));
        var profileId = Assert.Single(api.Sqids.Decode(published.Profiles[0].Id));
        var studentHttp = new HttpContextAccessor { HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, data.Student.Id.ToString())]))
        } };
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["JudgeIntegration:NativeEnabled"] = "true" }).Build();
        var admissions = new ProblemSubmissionService(api.DbFactory, new CurrentUserService(studentHttp), api.Sqids, configuration: config);
        var source = native ? "int main(void) { return 0; }" : "print(1)";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        await using var gate = await api.OpenDbAsync();
        await using var tx = await gate.Database.BeginTransactionAsync(ct);
        if (admissionFirst)
        {
            await gate.Database.ExecuteSqlRawAsync("LOCK TABLE problem_submissions IN SHARE MODE", ct);
            var admitted = admissions.AdmitAsync(activityId, profileId, source, ct);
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
            await ExpectAsync(JsonAsync(owner, HttpMethod.Put, Root + "/" + published.Id, csrf, Draft() with
            {
                CreationOperationId = null, ExpectedRevision = after.Revision, Languages = ["Cpp"]
            }), HttpStatusCode.Conflict);
            return;
        }

        await CodingProblemLock.AcquireAsync(gate, activityId, shared: false, ct);
        var admission = admissions.AdmitAsync(activityId, profileId, source, ct);
        await WaitForBlockedLock(gate, "advisory", ct);
        await gate.CourseActivities.Where(row => row.Id == activityId).ExecuteUpdateAsync(
            setters => setters.SetProperty(row => row.IsPublished, false), ct);
        await tx.CommitAsync(ct);
        Assert.Equal(ProblemSubmissionService.NotFoundCode, (await admission).Error?.Code);
    }

    [Fact]
    public async Task AvailabilityIsAnOwnerScopedRevisionedWriteIndependentOfAuthoring()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        using var other = await data.LoginAsync(data.OtherInstructor);
        using var student = await data.LoginAsync(data.Student);
        var csrf = await CsrfAsync(owner);
        var initial = await Create(owner, csrf, data);
        var root = Root + "/" + initial.Id;
        var url = root + "/availability";
        var request = new { expectedRevision = initial.Revision, availableFrom = "2025-12-15T15:00:00.123456+07:00" };
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url, null, request), HttpStatusCode.BadRequest);
        await ExpectAsync(JsonAsync(other, HttpMethod.Put, url, await CsrfAsync(other), request), HttpStatusCode.NotFound);
        await ExpectAsync(JsonAsync(student, HttpMethod.Put, url, await CsrfAsync(student), request), HttpStatusCode.Forbidden);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url, csrf, new { request.availableFrom }), (HttpStatusCode)428);

        var set = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Put, url, csrf, request));
        Assert.Equal(new DateTime(2025, 12, 15, 8, 0, 0, DateTimeKind.Utc).AddTicks(1_234_560), set.AvailableFrom);
        Assert.Null(set.AvailableUntil);
        Assert.NotEqual(initial.Revision, set.Revision);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url, csrf, request), HttpStatusCode.PreconditionFailed);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url, csrf, new
        {
            expectedRevision = set.Revision, availableUntil = "2025-12-15T08:00:00Z"
        }), HttpStatusCode.BadRequest);
        var reloaded = await ReadAsync<ManagedCodingProblem>(owner.GetAsync(root));
        Assert.Equal(set.Revision, reloaded.Revision);
        Assert.Equal(set.AvailableFrom, reloaded.AvailableFrom);
        Assert.Null(reloaded.AvailableUntil);

        var published = await Publish(owner, csrf, await Save(owner, csrf, reloaded, Visible, Hidden), true);
        var scheduled = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Put, url, csrf, new
        {
            expectedRevision = published.Revision, availableUntil = "2025-12-16T08:00:00Z"
        }));
        Assert.True(scheduled.IsPublished);
        Assert.Equal(published.AvailableFrom, scheduled.AvailableFrom);
        Assert.NotNull(scheduled.AvailableUntil);

        await using var db = await api.OpenDbAsync();
        var activity = Assert.Single(api.Sqids.Decode(scheduled.Id));
        var problem = await db.CodingProblems.SingleAsync(row => row.ActivityId == activity);
        var submission = new ProblemSubmission
        {
            ProblemId = problem.Id, ProfileId = Assert.Single(api.Sqids.Decode(scheduled.Profiles[0].Id)),
            UserId = data.Student.Id, SubmittedCode = "print(1)", Status = SubmissionStatus.Accepted, IsDeleted = true
        };
        db.ProblemSubmissions.Add(submission);
        await db.SaveChangesAsync();
        var cleared = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Put, url, csrf, new
        {
            expectedRevision = scheduled.Revision, availableUntil = (string?)null
        }));
        Assert.True(cleared.IsPublished);
        Assert.True(cleared.HasRetainedSubmissions);
        Assert.Null(cleared.AvailableUntil);
        Assert.Equal(scheduled.AvailableFrom, cleared.AvailableFrom);
        Assert.Equal(scheduled.Cases, cleared.Cases);
        Assert.Equal(scheduled.Profiles, cleared.Profiles);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, url, csrf, new
        {
            expectedRevision = cleared.Revision, title = "Forbidden", languages = new[] { "C" }
        }), HttpStatusCode.BadRequest);
        var withdrawn = await Publish(owner, csrf, cleared, false);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, root, csrf, Draft() with
        {
            CreationOperationId = null, ExpectedRevision = withdrawn.Revision
        }), HttpStatusCode.Conflict);
        await ExpectAsync(JsonAsync(owner, HttpMethod.Put, root + "/test-cases", csrf,
            new CodingCasesRequest(withdrawn.Revision, [])), HttpStatusCode.Conflict);
        var unscheduled = await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Put, url, csrf, new
        {
            expectedRevision = withdrawn.Revision, availableFrom = (string?)null
        }));
        Assert.Null(unscheduled.AvailableFrom);
        Assert.Equal(published.Title, unscheduled.Title);
        var retained = await db.ProblemSubmissions.IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == submission.Id);
        Assert.True(retained.IsDeleted);
        Assert.Equal(SubmissionStatus.Accepted, retained.Status);
        Assert.Null(retained.DispatchToken);
    }

    [Fact]
    public async Task AdmissionSamplesTheClockAfterRecoveryWaitsPastClosing()
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var published = await Publish(owner, csrf, await Save(owner, csrf, await Create(owner, csrf, data), Visible, Hidden), true);
        var activityId = Assert.Single(api.Sqids.Decode(published.Id));
        var profileId = Assert.Single(api.Sqids.Decode(published.Profiles[0].Id));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        await using var gate = await api.OpenDbAsync();
        var close = (await JudgeDatabaseClock.ReadUtcAsync(gate, ct)).AddSeconds(4);
        await ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Put, Root + "/" + published.Id + "/availability",
            csrf, new { expectedRevision = published.Revision, availableUntil = close }));
        await using var tx = await gate.Database.BeginTransactionAsync(ct);
        await gate.Database.ExecuteSqlRawAsync("LOCK TABLE problem_submissions IN SHARE MODE", ct);
        var admission = Admissions(data).AdmitAsync(activityId, profileId, "print(1)", ct);
        await WaitForBlockedLock(gate, "relation", ct);
        Assert.True(await JudgeDatabaseClock.ReadUtcAsync(gate, ct) < close);
        while (await JudgeDatabaseClock.ReadUtcAsync(gate, ct) < close)
            await Task.Delay(50, ct);
        await tx.CommitAsync(ct);
        Assert.Equal(ProblemSubmissionService.ClosedCode, (await admission).Error?.Code);
        Assert.False(await gate.ProblemSubmissions.AnyAsync(row => row.UserId == data.Student.Id, ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AdmissionAndAvailabilityHonorBothLockOrders(bool admissionFirst)
    {
        await using var data = new WorkspaceData(api);
        await data.SeedAsync();
        using var owner = await data.LoginAsync(data.Owner);
        var csrf = await CsrfAsync(owner);
        var published = await Publish(owner, csrf, await Save(owner, csrf, await Create(owner, csrf, data), Visible, Hidden), true);
        var activityId = Assert.Single(api.Sqids.Decode(published.Id));
        var profileId = Assert.Single(api.Sqids.Decode(published.Profiles[0].Id));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        await using var gate = await api.OpenDbAsync();
        await using var tx = await gate.Database.BeginTransactionAsync(ct);
        var admissions = Admissions(data);
        Task<ManagedCodingProblem> Close() => ReadAsync<ManagedCodingProblem>(JsonAsync(owner, HttpMethod.Put,
            Root + "/" + published.Id + "/availability", csrf, new
            {
                expectedRevision = published.Revision, availableUntil = "2020-01-01T00:00:00Z"
            }));

        if (admissionFirst)
        {
            await gate.Database.ExecuteSqlRawAsync("LOCK TABLE problem_submissions IN SHARE MODE", ct);
            var admitted = admissions.AdmitAsync(activityId, profileId, "print(1)", ct);
            await WaitForBlockedLock(gate, "relation", ct);
            var closing = Close();
            await WaitForAdvisoryWaiter(gate, activityId, ct);
            await tx.CommitAsync(ct);
            Assert.True((await admitted).IsSuccess);
            Assert.True((await closing).HasRetainedSubmissions);
            Assert.Equal(SubmissionStatus.Queued, await gate.ProblemSubmissions
                .Where(row => row.UserId == data.Student.Id).Select(row => row.Status).SingleAsync(ct));
            return;
        }

        // Queue the exclusive writer behind this shared lock, then queue admission behind the writer.
        await CodingProblemLock.AcquireAsync(gate, activityId, shared: true, ct);
        var first = Close();
        await WaitForAdvisoryWaiter(gate, activityId, ct);
        var second = admissions.AdmitAsync(activityId, profileId, "print(1)", ct);
        await WaitForAdvisoryWaiter(gate, activityId, ct, "ShareLock");
        await tx.CommitAsync(ct);
        Assert.False((await first).HasRetainedSubmissions);
        Assert.Equal(ProblemSubmissionService.ClosedCode, (await second).Error?.Code);
        Assert.False(await gate.ProblemSubmissions.AnyAsync(row => row.UserId == data.Student.Id, ct));
    }

    private ProblemSubmissionService Admissions(WorkspaceData data)
    {
        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, data.Student.Id.ToString())]))
        } };
        return new ProblemSubmissionService(api.DbFactory, new CurrentUserService(accessor), api.Sqids);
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

    private static async Task WaitForAdvisoryWaiter(AppDbContext gate, long activityId, CancellationToken ct, string mode = "ExclusiveLock")
    {
        var key = FormattableString.Invariant($"vp-lms:coding-problem:{activityId}");
        while (!await gate.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM pg_locks AS waiting
                WHERE waiting.locktype = 'advisory' AND NOT waiting.granted
                  AND waiting.objsubid = 1 AND waiting.mode = {mode}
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
