using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Backend.Api.Tests.Core;
using Backend.Api.Core.Types;
using Backend.Api.Services.Common;
using Backend.Api.Services.Submissions;
using Backend.Judge.Contracts;
using Backend.JudgeWorker.Services;
using Backend.JudgeWorker.Types;
using Backend.Persistence.Data.Configurations;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Entities.Users;
using Backend.Persistence.Judge;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class JudgeLifecyclePostgresTests(WorkspaceApiFactory api)
{
    private static CancellationToken Ct => CancellationToken.None;
    private ProblemSubmissionLifecycle Lifecycle => new(api.DbFactory);

    [Theory]
    [InlineData(ProgrammingLanguage.C, JudgeExecutionKind.C17, false)]
    [InlineData(ProgrammingLanguage.Cpp, JudgeExecutionKind.Cpp17, false)]
    [InlineData(ProgrammingLanguage.Cpp, JudgeExecutionKind.Cpp17, true)]
    public async Task CompiledClaimsAndDiagnosticsAreFencedAndAdmissionRemainsClosed(
        ProgrammingLanguage language, JudgeExecutionKind executionKind, bool expire)
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var profile = await fixture.AddCompiledProfileAsync(language);
        const string source = "int main(void) { return unknown; }";
        var blocked = await fixture.Service(fixture.Workspace.Student).SubmitAsync(
            fixture.First.ActivityId, profile.Id, source, Ct);
        Assert.Equal("judge.execution_unavailable", blocked.Error?.Code);

        await using var db = await api.OpenDbAsync();
        Assert.False(await db.ProblemSubmissions.AnyAsync(row => row.ProblemId == fixture.First.Id));
        var result = await Lifecycle.AdmitAsync(db, fixture.Workspace.Student.Id, fixture.First.Id, profile.Id, source, default, Ct);
        var admission = Assert.IsType<JudgeAdmission>(result.Admission);
        var claim = Assert.IsType<JudgeClaim>(await Lifecycle.ClaimAsync(admission.SubmissionId, admission.DispatchToken, Ct));
        Assert.Equal(executionKind, claim.ExecutionKind);
        Assert.Equal(source, claim.SourceCode);
        Assert.Equal(fixture.FirstCases.Length, claim.Cases.Count);
        const string diagnostic = "source:1: error: unknown\u001b\u202e";
        Assert.False(await Lifecycle.FinalizeAsync(admission.SubmissionId, Guid.NewGuid(),
            SubmissionStatus.CompilationError, [], Ct, diagnostic));
        Assert.False(await Lifecycle.FinalizeAsync(admission.SubmissionId, admission.DispatchToken,
            SubmissionStatus.CompilationError, [new JudgeCaseOutcome(claim.Cases[0].Id, false)], Ct, diagnostic));
        if (expire)
            await fixture.ExpireAsync(admission);
        Assert.Equal(!expire, await Lifecycle.FinalizeAsync(admission.SubmissionId, admission.DispatchToken,
            SubmissionStatus.CompilationError, [], Ct, diagnostic));
        Assert.False(await Lifecycle.FinalizeAsync(admission.SubmissionId, admission.DispatchToken,
            SubmissionStatus.CompilationError, [], Ct, "late"));
        var stored = await db.ProblemSubmissions.AsNoTracking().SingleAsync(row => row.Id == admission.SubmissionId);
        Assert.Equal(expire ? SubmissionStatus.Running : SubmissionStatus.CompilationError, stored.Status);
        Assert.Equal(expire ? null : "source:1: error: unknown", stored.CompileError);
        Assert.All(await fixture.ResultsAsync(admission), result =>
        {
            Assert.Null(result.IsAccepted);
            Assert.False(result.HasStudentDiagnostics);
            Assert.Null(result.RuntimeOutput);
            Assert.Null(result.RuntimeError);
        });
    }

    [Fact]
    public async Task ProcessorUsesGuardedClaimAndFinalizationWithoutADockerHost()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var admitted = await fixture.AdmitAsync();
        var judge = new ClaimedJudge();
        var processor = new SubmissionProcessor(api.DbFactory, judge, Options.Create(new JudgeLifecycleLimits()));
        Assert.Equal(ProcessingResult.Obsolete, await processor.ProcessAsync(new JudgeSubmissionMessage(admitted.SubmissionId, Guid.Empty), Ct));
        Assert.Equal(ProcessingResult.Finalized, await processor.ProcessAsync(new JudgeSubmissionMessage(admitted.SubmissionId, admitted.DispatchToken), Ct));
        Assert.Equal(ProcessingResult.Obsolete, await processor.ProcessAsync(new JudgeSubmissionMessage(admitted.SubmissionId, admitted.DispatchToken), Ct));
        Assert.Equal(1, judge.Calls);
        Assert.Equal(SubmissionStatus.SystemError, await fixture.StatusAsync(admitted));
        var rows = await fixture.ResultsAsync(admitted);
        Assert.Equal(fixture.FirstCases.Select(test => test.Id), rows.Select(result => result.TestCaseId));
        Assert.True(rows[0].IsAccepted);
        Assert.All(rows[1..], result => Assert.Null(result.IsAccepted));
    }

    private sealed class ClaimedJudge : IJudgeService
    {
        internal int Calls { get; private set; }
        public Task<JudgeResult> JudgeAsync(JudgeClaim claim, long started, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new JudgeResult(SubmissionStatus.SystemError, [new(claim.Cases[0].Id, true)]));
        }
    }

    [Fact]
    public async Task ConcurrentAdmissionIsUniqueAcrossProblemsAndIndependentBetweenStudents()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var admitted = await Task.WhenAll(
            fixture.Service(fixture.Workspace.Student).AdmitAsync(fixture.First.ActivityId, fixture.FirstProfile.Id, "print(1)", Ct),
            fixture.Service(fixture.Workspace.Student).AdmitAsync(fixture.Second.ActivityId, fixture.SecondProfile.Id, "print(2)", Ct));
        var winner = Assert.Single(admitted, result => result.IsSuccess).Value!;
        Assert.Equal(ProblemSubmissionService.ActiveSubmissionCode, Assert.Single(admitted, result => !result.IsSuccess).Error!.Code);

        var peer = await fixture.Service(fixture.Workspace.Unenrolled)
            .AdmitAsync(fixture.First.ActivityId, fixture.FirstProfile.Id, "print(3)", Ct);
        Assert.True(peer.IsSuccess);
        Assert.NotEqual(winner.DispatchToken, peer.Value!.DispatchToken);

        await using var db = await api.OpenDbAsync();
        var row = await db.ProblemSubmissions.SingleAsync(item => item.Id == winner.SubmissionId);
        var now = await db.Database.SqlQuery<DateTime>($"""SELECT clock_timestamp() AS "Value" """).SingleAsync();
        Assert.InRange((row.WorkExpiresAt!.Value - now).TotalSeconds, 100, 120);
        Assert.Equal(SubmissionStatus.Queued, row.Status);
        db.ProblemSubmissions.Add(new ProblemSubmission
        {
            UserId = fixture.Workspace.Student.Id, ProblemId = fixture.Second.Id, ProfileId = fixture.SecondProfile.Id,
            SubmittedCode = "print(4)", Status = SubmissionStatus.Running, DispatchToken = Guid.NewGuid(),
            WorkExpiresAt = now.AddMinutes(1)
        });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(ProblemSubmissionConfiguration.OneActiveSubmissionIndex,
            Assert.IsType<PostgresException>(error.InnerException).ConstraintName);
    }

    [Fact]
    public async Task InternalAdmissionAndDisabledHttpEndpointShareTheValidationBoundary()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var student = fixture.Service(fixture.Workspace.Student);
        var wrongProfile = await student.AdmitAsync(fixture.First.ActivityId, fixture.SecondProfile.Id, "print(1)", Ct);
        Assert.Equal("judge.invalid_profile", wrongProfile.Error?.Code);
        Assert.Equal("judge.invalid_source", (await student.AdmitAsync(fixture.First.ActivityId,
            fixture.FirstProfile.Id, " ", Ct)).Error?.Code);

        using var client = await fixture.Workspace.LoginAsync(fixture.Workspace.Student);
        var antiforgery = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/antiforgery/token");
        using var post = new HttpRequestMessage(HttpMethod.Post, $"/api/coding-submissions/{api.Encode(fixture.First.ActivityId)}")
        {
            Content = JsonContent.Create(new ProblemSubmissionRequest(api.Encode(fixture.FirstProfile.Id), "print(1)"))
        };
        post.Headers.Add("X-CSRF-TOKEN", antiforgery.GetProperty("token").GetString());
        using var response = await client.SendAsync(post);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("judge.execution_unavailable", await response.Content.ReadAsStringAsync());
        await using var db = await api.OpenDbAsync();
        Assert.False(await db.ProblemSubmissions.AnyAsync(row => row.UserId == fixture.Workspace.Student.Id));
    }

    [Fact]
    public async Task PublicationOutcomesOnlyChangeAStillQueuedMatchingRow()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var queued = await fixture.AdmitAsync();
        var lifecycle = Lifecycle;
        foreach (var outcome in new[] { JudgePublicationOutcome.Confirmed, JudgePublicationOutcome.Ambiguous })
        {
            var projected = await lifecycle.RecordPublicationAsync(queued.SubmissionId, queued.DispatchToken, outcome, Ct);
            Assert.Equal(SubmissionStatus.Queued, projected?.Status);
            Assert.False(projected!.FailedWhileQueued);
        }

        Assert.Null(await lifecycle.RecordPublicationAsync(queued.SubmissionId, Guid.NewGuid(), JudgePublicationOutcome.Failed, Ct));
        var failure = await lifecycle.RecordPublicationAsync(queued.SubmissionId, queued.DispatchToken, JudgePublicationOutcome.Failed, Ct);
        Assert.Equal(SubmissionStatus.SystemError, failure?.Status);
        Assert.True(failure!.FailedWhileQueued);
        Assert.Null(await lifecycle.ClaimAsync(queued.SubmissionId, queued.DispatchToken, Ct));

        var next = await fixture.AdmitAsync();
        var failed = lifecycle.RecordPublicationAsync(next.SubmissionId, next.DispatchToken, JudgePublicationOutcome.Failed, Ct);
        var claim = lifecycle.ClaimAsync(next.SubmissionId, next.DispatchToken, Ct);
        await Task.WhenAll(failed, claim);
        var claimed = await claim;
        var persisted = await fixture.StatusAsync(next);
        Assert.Equal(claimed is null ? SubmissionStatus.SystemError : SubmissionStatus.Running, persisted);
        Assert.Equal(claimed is null, (await failed)!.FailedWhileQueued);
    }

    [Fact]
    public async Task ClaimIsAtomicAndRejectsInvalidAndRepeatedDeliveries()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var queued = await fixture.AdmitAsync();
        var lifecycle = Lifecycle;
        Assert.Null(await lifecycle.ClaimAsync(queued.SubmissionId, Guid.Empty, Ct));
        Assert.Null(await lifecycle.ClaimAsync(queued.SubmissionId, Guid.NewGuid(), Ct));
        Assert.Null(await lifecycle.ClaimAsync(long.MaxValue, queued.DispatchToken, Ct));
        var claimed = await Task.WhenAll(
            lifecycle.ClaimAsync(queued.SubmissionId, queued.DispatchToken, Ct),
            lifecycle.ClaimAsync(queued.SubmissionId, queued.DispatchToken, Ct));
        var claim = Assert.Single(claimed.OfType<JudgeClaim>());
        Assert.Equal("print(1)", claim.SourceCode);
        Assert.Equal(fixture.FirstCases.Select(test => test.Id), claim.Cases.Select(test => test.Id));
        Assert.Equal(SubmissionStatus.Running, await fixture.StatusAsync(queued));
        Assert.All(await fixture.ResultsAsync(queued), result => Assert.Null(result.IsAccepted));

        var rejected = await lifecycle.RecordPublicationAsync(queued.SubmissionId, queued.DispatchToken, JudgePublicationOutcome.Failed, Ct);
        Assert.Equal(SubmissionStatus.Running, rejected?.Status);
        Assert.False(rejected!.FailedWhileQueued);

        var outcomes = claim.Cases.Select(test => new JudgeCaseOutcome(test.Id, true)).ToArray();
        var finalized = await Task.WhenAll(
            lifecycle.FinalizeAsync(queued.SubmissionId, queued.DispatchToken, SubmissionStatus.Accepted, outcomes, Ct),
            lifecycle.FinalizeAsync(queued.SubmissionId, queued.DispatchToken, SubmissionStatus.Accepted, outcomes, Ct));
        Assert.Single(finalized, accepted => accepted);
        Assert.Equal(SubmissionStatus.Accepted, await fixture.StatusAsync(queued));
        Assert.Equal(claim.Cases.Count, (await fixture.ResultsAsync(queued)).Length);
        Assert.All(await fixture.ResultsAsync(queued), result => Assert.True(result.IsAccepted));
        Assert.Null(await lifecycle.ClaimAsync(queued.SubmissionId, queued.DispatchToken, Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleRowsReleaseTheStudentAcrossProblemsAndCannotBeUsedAgain(bool running)
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var queued = await fixture.AdmitAsync();
        var lifecycle = Lifecycle;
        if (running)
            Assert.NotNull(await lifecycle.ClaimAsync(queued.SubmissionId, queued.DispatchToken, Ct));
        Assert.Equal(0, await lifecycle.RecoverExpiredAsync(fixture.Workspace.Student.Id, null, Ct));

        await fixture.ExpireAsync(queued);
        Assert.Null(await lifecycle.ClaimAsync(queued.SubmissionId, queued.DispatchToken, Ct));
        var replacement = await fixture.Service(fixture.Workspace.Student)
            .AdmitAsync(fixture.Second.ActivityId, fixture.SecondProfile.Id, "print(2)", Ct);

        Assert.True(replacement.IsSuccess);
        Assert.Equal(SubmissionStatus.SystemError, await fixture.StatusAsync(queued));
        Assert.False(await lifecycle.FinalizeAsync(queued.SubmissionId, queued.DispatchToken, SubmissionStatus.SystemError, [], Ct));
        Assert.All(await fixture.ResultsAsync(queued), result => Assert.Null(result.IsAccepted));
    }

    [Fact]
    public async Task RecoveryAndLateFinalizationContendForTheSameRow()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var admitted = await fixture.AdmitAsync();
        var lifecycle = Lifecycle;
        var claim = (await lifecycle.ClaimAsync(admitted.SubmissionId, admitted.DispatchToken, Ct))!;
        var outcomes = claim.Cases.Select(test => new JudgeCaseOutcome(test.Id, true)).ToArray();
        await fixture.ExpireAsync(admitted);

        await using var db = await api.OpenDbAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.SqlQuery<long>($"""
            SELECT id AS "Value" FROM problem_submissions WHERE id = {admitted.SubmissionId} FOR UPDATE
            """).ToListAsync();
        var finalization = lifecycle.FinalizeAsync(admitted.SubmissionId, admitted.DispatchToken, SubmissionStatus.Accepted, outcomes, Ct);
        var recovery = lifecycle.RecoverExpiredAsync(fixture.Workspace.Student.Id, admitted.SubmissionId, Ct);
        await transaction.CommitAsync();
        await Task.WhenAll(finalization, recovery);
        Assert.False(await finalization);
        Assert.Equal(1, await recovery);
        Assert.Equal(SubmissionStatus.SystemError, await fixture.StatusAsync(admitted));
        Assert.All(await fixture.ResultsAsync(admitted), result => Assert.Null(result.IsAccepted));
    }

    [Fact]
    public async Task AuthorizedReadRecoversExpiredRowsAndPeerReadDoesNot()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var admitted = await fixture.AdmitAsync();
        await fixture.ExpireAsync(admitted);
        using var peer = await fixture.Workspace.LoginAsync(fixture.Workspace.Unenrolled);
        using var denied = await peer.GetAsync(fixture.ResultUrl(admitted));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(SubmissionStatus.Queued, await fixture.StatusAsync(admitted));

        using var student = await fixture.Workspace.LoginAsync(fixture.Workspace.Student);
        var result = await student.GetFromJsonAsync<ProblemSubmissionResponse>(fixture.ResultUrl(admitted));
        Assert.Equal("SystemError", result?.Status);
        Assert.Equal(SubmissionStatus.SystemError, await fixture.StatusAsync(admitted));
    }

    [Theory]
    [InlineData("untrusted")]
    [InlineData("foreign profile")]
    [InlineData("changed command")]
    [InlineData("oversized source")]
    [InlineData("no cases")]
    [InlineData("case count")]
    [InlineData("case bytes")]
    public async Task ClaimRejectsInvalidWorkerConfigurationWithoutCapturingCases(string change)
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var queued = await fixture.AdmitAsync();
        await using var db = await api.OpenDbAsync();
        var profiles = db.CompilerProfiles.Where(row => row.Id == fixture.FirstProfile.Id);
        var submissions = db.ProblemSubmissions.Where(row => row.Id == queued.SubmissionId);
        var tests = db.ProblemTestCases.Where(row => row.ProblemId == fixture.First.Id);
        switch (change)
        {
            case "untrusted":
                await profiles.ExecuteUpdateAsync(set => set.SetProperty(row => row.IsTrusted, false));
                break;
            case "foreign profile":
                await submissions.ExecuteUpdateAsync(set => set.SetProperty(row => row.ProfileId, fixture.SecondProfile.Id));
                break;
            case "changed command":
                await profiles.ExecuteUpdateAsync(set => set.SetProperty(row => row.RunCmd, "unexpected"));
                break;
            case "oversized source":
                await submissions.ExecuteUpdateAsync(set => set.SetProperty(row => row.SubmittedCode, new string('é', 32769)));
                break;
            case "no cases":
                await tests.ExecuteUpdateAsync(set => set.SetProperty(row => row.IsDeleted, true));
                break;
            case "case bytes":
                await tests.Where(test => test.OrderIndex == 0)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.ExpectedOutput, new string('é', 8193)));
                break;
        }

        var lifecycle = new ProblemSubmissionLifecycle(api.DbFactory,
            new JudgeLifecycleLimits { MaxTestCases = change == "case count" ? 2 : 8 });
        Assert.Null(await lifecycle.ClaimAsync(queued.SubmissionId, queued.DispatchToken, Ct));
        Assert.Equal(SubmissionStatus.SystemError, await fixture.StatusAsync(queued));
        Assert.Empty(await fixture.ResultsAsync(queued));
    }

    [Fact]
    public async Task CapturedOrderAndVisibilityBoundTheStudentProjection()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var queued = await fixture.AdmitAsync();
        var lifecycle = Lifecycle;
        var claim = (await lifecycle.ClaimAsync(queued.SubmissionId, queued.DispatchToken, Ct))!;
        var cases = claim.Cases;
        Assert.False(await lifecycle.FinalizeAsync(queued.SubmissionId, queued.DispatchToken, SubmissionStatus.Accepted,
            [new(cases[0].Id, true)], Ct));
        Assert.False(await lifecycle.FinalizeAsync(queued.SubmissionId, queued.DispatchToken, SubmissionStatus.SystemError,
            [new(long.MaxValue, true)], Ct));
        Assert.All(await fixture.ResultsAsync(queued), result => Assert.Null(result.IsAccepted));

        Assert.True(await lifecycle.FinalizeAsync(queued.SubmissionId, queued.DispatchToken, SubmissionStatus.SystemError,
            [new(cases[0].Id, false, true, "visible-from-first"), new(cases[1].Id, false, true, "secret-from-hidden"),
             new(cases[2].Id, true)], Ct));

        await using var db = await api.OpenDbAsync();
        var hidden = await db.ProblemTestCases.SingleAsync(test => test.Id == cases[1].Id);
        var first = await db.ProblemTestCases.SingleAsync(test => test.Id == cases[0].Id);
        hidden.IsVisible = true;
        first.OrderIndex = 20;
        db.ProblemTestCases.Add(new ProblemTestCase { ProblemId = fixture.First.Id, OrderIndex = 10, Input = "new", ExpectedOutput = "new", IsVisible = true });
        await db.SaveChangesAsync();

        using var student = await fixture.Workspace.LoginAsync(fixture.Workspace.Student);
        var body = await student.GetFromJsonAsync<ProblemSubmissionResponse>(fixture.ResultUrl(queued));
        Assert.Equal(new[] { cases[0].Id, cases[2].Id, cases[3].Id }.Select(api.Encode),
            body!.VisibleResults.Select(test => test.TestCaseId));
        Assert.Equal(new[] { "Failed", "Passed", "Unevaluated" }, body.VisibleResults.Select(test => test.Outcome));
        Assert.Equal("visible-from-first", body.VisibleResults[0].Stdout);
        Assert.Equal("Failed", Assert.Single(body.HiddenResults).Outcome);
        Assert.Null((await fixture.ResultsAsync(queued)).Single(result => result.TestCaseId == cases[1].Id).RuntimeOutput);

        first.IsVisible = false;
        var deleted = await db.ProblemTestCases.SingleAsync(test => test.Id == cases[3].Id);
        deleted.IsDeleted = true;
        await db.SaveChangesAsync();
        var redacted = await student.GetAsync(fixture.ResultUrl(queued));
        using (redacted)
        {
            var json = await redacted.Content.ReadAsStringAsync();
            Assert.DoesNotContain("visible-from-first", json);
            Assert.DoesNotContain("secret-from-hidden", json);
            var result = await redacted.Content.ReadFromJsonAsync<ProblemSubmissionResponse>();
            Assert.Equal(api.Encode(cases[2].Id), Assert.Single(result!.VisibleResults).TestCaseId);
            Assert.Equal(new[] { "Failed", "Failed", "Unevaluated" }, result.HiddenResults.Select(test => test.Outcome));
        }
    }

    [Fact]
    public async Task CapturedUniquenessFailureRollsBackTheClaim()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var queued = await fixture.AdmitAsync();
        await using var db = await api.OpenDbAsync();
        db.ProblemTestResults.Add(new ProblemTestResult
        {
            SubmissionId = queued.SubmissionId, TestCaseId = fixture.FirstCases[0].Id,
            CapturedOrder = fixture.FirstCases[0].OrderIndex, CapturedVisible = true
        });
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Lifecycle.ClaimAsync(queued.SubmissionId, queued.DispatchToken, Ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        Assert.Equal(SubmissionStatus.Queued, await fixture.StatusAsync(queued));
        Assert.Single(await fixture.ResultsAsync(queued));
    }

    private sealed class Fixture(WorkspaceApiFactory api) : IAsyncDisposable
    {
        internal WorkspaceData Workspace { get; } = new(api);
        internal CodingProblem First { get; private set; } = null!;
        internal CodingProblem Second { get; private set; } = null!;
        internal CompilerProfile FirstProfile { get; private set; } = null!;
        internal CompilerProfile SecondProfile { get; private set; } = null!;
        internal ProblemTestCase[] FirstCases { get; private set; } = [];
        private Compiler compiler = null!;
        private long? createdCompiledCompiler;

        internal static async Task<Fixture> CreateAsync(WorkspaceApiFactory api)
        {
            var fixture = new Fixture(api);
            try
            {
                await fixture.SeedAsync();
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        private async Task SeedAsync()
        {
            await Workspace.SeedAsync();
            await using var db = await api.OpenDbAsync();
            db.Enrollments.Add(new Enrollment { CourseId = Workspace.Course.Id, UserId = Workspace.Unenrolled.Id });
            compiler = new Compiler { Name = $"lifecycle-{Guid.NewGuid():N}", Language = ProgrammingLanguage.Python,
                SourceFileName = TrustedCompilerProfiles.PythonSourceFile, ApplicationName = TrustedCompilerProfiles.PythonExecutable };
            First = MakeProblem(30);
            Second = MakeProblem(40);
            FirstProfile = AddProfile(First);
            SecondProfile = AddProfile(Second);
            FirstCases = Enumerable.Range(0, 4).Select(index => new ProblemTestCase
            {
                OrderIndex = index, Input = $"input-{index}", ExpectedOutput = $"output-{index}", IsVisible = index != 1
            }).ToArray();
            foreach (var test in FirstCases)
                First.TestCases.Add(test);
            Second.TestCases.Add(new ProblemTestCase { OrderIndex = 0, Input = "2", ExpectedOutput = "2", IsVisible = true });
            db.CodingProblems.AddRange(First, Second);
            await db.SaveChangesAsync();
        }

        private CodingProblem MakeProblem(int order) => new()
        {
            Activity = new CourseActivity { ModuleId = Workspace.MainModule.Id, Type = ActivityType.Problem,
                Title = $"Lifecycle {order}", OrderIndex = order, IsPublished = true },
            ProblemStatementMarkdown = "Judge lifecycle test", FunctionSignature = "stdin/stdout"
        };

        private CompilerProfile AddProfile(CodingProblem problem)
        {
            var profile = new CompilerProfile { Compiler = compiler, IsTrusted = true,
                Name = TrustedCompilerProfiles.PythonProfileName, RunCmd = TrustedCompilerProfiles.PythonRunCommand };
            problem.Profiles.Add(profile);
            return profile;
        }

        internal ProblemSubmissionService Service(User user)
        {
            // The internal admission seam uses the caller identity. HTTP checks exercise real JWT login.
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())], "test-seam");
            var context = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
            return new ProblemSubmissionService(api.DbFactory, new CurrentUserService(new CallerContext(context)), api.Sqids);
        }

        internal async Task<CompilerProfile> AddCompiledProfileAsync(ProgrammingLanguage language)
        {
            await using var db = await api.OpenDbAsync();
            var profile = CompiledJudgeTests.CompiledProfile(language);
            profile.ProblemId = First.Id;
            var existing = await db.Compilers.SingleOrDefaultAsync(row => row.Name == profile.Compiler.Name);
            if (existing is not null)
                profile.Compiler = existing;
            db.CompilerProfiles.Add(profile);
            await db.SaveChangesAsync();
            if (existing is null)
                createdCompiledCompiler = profile.CompilerId;
            return profile;
        }

        private sealed class CallerContext(HttpContext context) : IHttpContextAccessor
        {
            public HttpContext? HttpContext { get; set; } = context;
        }

        internal async Task<JudgeAdmission> AdmitAsync()
        {
            var result = await Service(Workspace.Student).AdmitAsync(First.ActivityId, FirstProfile.Id, "print(1)", Ct);
            Assert.True(result.IsSuccess, result.Error?.Message);
            return result.Value!;
        }

        internal string ResultUrl(JudgeAdmission admission) => $"/api/coding-submissions/{api.Encode(admission.SubmissionId)}";

        internal async Task<SubmissionStatus> StatusAsync(JudgeAdmission admission)
        {
            await using var db = await api.OpenDbAsync();
            return await db.ProblemSubmissions.Where(row => row.Id == admission.SubmissionId).Select(row => row.Status).SingleAsync();
        }

        internal async Task<ProblemTestResult[]> ResultsAsync(JudgeAdmission admission)
        {
            await using var db = await api.OpenDbAsync();
            return await db.ProblemTestResults.Where(result => result.SubmissionId == admission.SubmissionId)
                .OrderBy(result => result.CapturedOrder).ToArrayAsync();
        }

        internal async Task ExpireAsync(JudgeAdmission admission)
        {
            await using var db = await api.OpenDbAsync();
            await db.Database.ExecuteSqlAsync($"""
                UPDATE problem_submissions SET work_expires_at = clock_timestamp() - interval '1 second'
                WHERE id = {admission.SubmissionId}
                """);
        }

        public async ValueTask DisposeAsync()
        {
            await using var db = await api.OpenDbAsync();
            if (First?.Id > 0 && Second?.Id > 0)
            {
                var submissions = db.ProblemSubmissions.IgnoreQueryFilters().Where(row => row.ProblemId == First.Id || row.ProblemId == Second.Id);
                await db.ProblemTestResults.IgnoreQueryFilters()
                    .Where(result => submissions.Any(row => row.Id == result.SubmissionId)).ExecuteDeleteAsync();
                await submissions.ExecuteDeleteAsync();
            }

            await Workspace.DisposeAsync();
            if (compiler?.Id > 0)
                await db.Compilers.Where(row => row.Id == compiler.Id).ExecuteDeleteAsync();
            if (createdCompiledCompiler is { } compiledId)
                await db.Compilers.Where(row => row.Id == compiledId).ExecuteDeleteAsync();
        }
    }
}
