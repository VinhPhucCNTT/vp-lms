using Backend.Api.Services.Judge;
using Backend.Judge.Contracts;
using Backend.Persistence.Judge;
using System.Net.Http.Headers;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Entities.Users;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Tests.Integration;

[Collection("PostgreSQL API")]
[Trait("Category", "Integration")]
public sealed class CodingProblemParticipationTests(WorkspaceApiFactory api)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationControlsAccessToExistingCodingSubmissionWithoutChangingIt(bool moduleOnly)
    {
        await using var data = await CreateFixtureAsync();
        using var owner = await data.Workspace.LoginAsync(data.Workspace.Owner);
        using var student = await data.Workspace.LoginAsync(data.Workspace.Student);
        var token = await InstructorCourseManagementTests.CsrfAsync(owner);
        var before = await InstructorCourseManagementTests.ReadAsync<JsonElement>(student.GetAsync(data.OwnResult));
        var moduleId = api.Encode(data.Workspace.MainModule.Id);
        if (moduleOnly)
            Assert.False((await InstructorModuleManagementTests.PublishAsync(owner, token, moduleId, false)).IsPublished);
        else
            await InstructorCourseManagementTests.ExpectAsync(InstructorCourseManagementTests.SendAsync(
                owner, HttpMethod.Post, data.Workspace.CourseUrl + "/unpublish", token), HttpStatusCode.OK);
        await ExpectAsync(HttpStatusCode.NotFound, student.GetAsync(data.Detail));
        await ExpectAsync(HttpStatusCode.NotFound, student.GetAsync(data.OwnResult));

        if (moduleOnly)
            Assert.True((await InstructorModuleManagementTests.PublishAsync(owner, token, moduleId, true)).IsPublished);
        else
            await InstructorCourseManagementTests.ExpectAsync(InstructorCourseManagementTests.SendAsync(
                owner, HttpMethod.Post, data.Workspace.CourseUrl + "/publish", token), HttpStatusCode.OK);
        await ExpectAsync(HttpStatusCode.OK, student.GetAsync(data.Detail));
        var restored = await InstructorCourseManagementTests.ReadAsync<JsonElement>(student.GetAsync(data.OwnResult));
        Assert.Equal(before.GetRawText(), restored.GetRawText());
        await using var db = await api.OpenDbAsync();
        var row = await db.ProblemSubmissions.SingleAsync(s => s.Id == data.Submission.Id);
        Assert.Equal(data.Submission.Status, row.Status);
        Assert.Equal(data.Submission.SubmittedCode, row.SubmittedCode);
    }

    [Fact]
    public async Task EnrolledStudentReadsOnlyVisibleExamplesAndTrustedProfiles()
    {
        await using var data = await CreateFixtureAsync();
        using var student = await data.Workspace.LoginAsync(data.Workspace.Student);

        using var open = await student.GetAsync(data.Detail);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        await using (var db = await api.OpenDbAsync())
        {
            await db.Courses.Where(course => course.Id == data.Workspace.Course.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(course => course.EnrollmentOpen, false));
        }

        using var closed = await student.GetAsync(data.Detail);
        var body = await closed.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        Assert.DoesNotContain("hidden-input", body);
        Assert.DoesNotContain("hidden-expected", body);
        Assert.DoesNotContain("disabled-command", body);
        Assert.DoesNotContain("main.py", body);
        var detail = await closed.Content.ReadFromJsonAsync<CodingProblemResponse>();
        Assert.Equal(data.ActivitySqid, detail!.ActivityId);
        Assert.Equal(api.Encode(data.Workspace.Course.Id), detail.CourseId);
        Assert.Equal(new[] { "sample-input", "sample-2" }, detail.Examples.Select(test => test.Input));
        var profile = Assert.Single(detail.CompilerProfiles);
        Assert.Equal(api.Encode(data.Trusted.Id), profile.Id);
        Assert.Equal("Python", profile.Language);
        Assert.NotEqual(api.Encode(data.Compiler.Id), profile.Id);

        var cases = await student.GetFromJsonAsync<ProblemTestCaseResponse[]>($"{data.Detail}/test-cases");
        Assert.Equal(detail.Examples, cases);
        var profiles = await student.GetFromJsonAsync<CompilerProfileResponse[]>($"{data.Detail}/compiler-profile");
        Assert.Equal(detail.CompilerProfiles, profiles);
    }

    [Fact]
    public async Task OnlyStudentRoleCanUseCodingRoutesAndManagementRoutesAreUnmapped()
    {
        await using var data = await CreateFixtureAsync();
        using var anonymous = api.CreateClient();
        using var teacher = await data.Workspace.LoginAsync(data.Workspace.Owner);
        using var admin = await data.Workspace.LoginAsync(data.Admin);
        using var student = await data.Workspace.LoginAsync(data.Workspace.Student);
        const string payload = "{}";
        foreach (var (client, status) in new[] { (anonymous, HttpStatusCode.Unauthorized),
            (teacher, HttpStatusCode.Forbidden), (admin, HttpStatusCode.Forbidden) })
        {
            await ExpectAsync(status, client.GetAsync(data.Detail));
            await ExpectAsync(status, client.GetAsync($"{data.Detail}/test-cases"));
            await ExpectAsync(status, client.GetAsync($"{data.Detail}/compiler-profile"));
            await ExpectAsync(status, client.GetAsync(data.OwnResult));
            await ExpectAsync(status, PostAsync(client, data.Submit, null,
                new ProblemSubmissionRequest(api.Encode(data.Trusted.Id), "print(1)")));
        }

        foreach (var client in new[] { student, teacher, admin })
        {
            await ExpectAsync(HttpStatusCode.NotFound, client.PostAsync("/api/compiler", JsonContent.Create(payload)));
            await ExpectAsync(HttpStatusCode.NotFound, client.PutAsync($"/api/compiler/{api.Encode(data.Compiler.Id)}", JsonContent.Create(payload)));
            await ExpectAsync(HttpStatusCode.NotFound, client.DeleteAsync($"/api/compiler/{api.Encode(data.Compiler.Id)}"));
            await ExpectAsync(HttpStatusCode.NotFound, client.PostAsync($"/api/coding-problems/module/{api.Encode(data.Workspace.MainModule.Id)}", JsonContent.Create(payload)));
            await ExpectAsync(HttpStatusCode.MethodNotAllowed, client.PostAsync($"{data.Detail}/test-cases", JsonContent.Create(payload)));
            await ExpectAsync(HttpStatusCode.NotFound, client.PutAsync($"{data.Detail}/compiler-profile/{api.Encode(data.Compiler.Id)}", JsonContent.Create(payload)));
            await ExpectAsync(HttpStatusCode.NotFound, client.GetAsync($"{data.Detail}/submissions"));
            await ExpectAsync(HttpStatusCode.NotFound, client.PostAsync($"/api/dev/judge-test/{data.ActivitySqid}", JsonContent.Create(payload)));
        }
    }

    [Theory]
    [InlineData("course draft")]
    [InlineData("course deleted")]
    [InlineData("module draft")]
    [InlineData("module deleted")]
    [InlineData("activity draft")]
    [InlineData("activity deleted")]
    [InlineData("problem deleted")]
    [InlineData("wrong type")]
    [InlineData("revoked")]
    [InlineData("nonstudent enrollment")]
    [InlineData("inactive student")]
    public async Task CurrentAccessIsRequiredOnEveryReadAndSubmit(string reason)
    {
        await using var data = await CreateFixtureAsync();
        using var student = await data.Workspace.LoginAsync(data.Workspace.Student);
        var token = await TokenAsync(student);
        await using var db = await api.OpenDbAsync();
        var course = await db.Courses.SingleAsync(course => course.Id == data.Workspace.Course.Id);
        var module = await db.CourseModules.SingleAsync(module => module.Id == data.Workspace.MainModule.Id);
        var activity = await db.CourseActivities.SingleAsync(activity => activity.Id == data.Problem.ActivityId);
        var problem = await db.CodingProblems.SingleAsync(problem => problem.Id == data.Problem.Id);
        var enrollment = await db.Enrollments.Include(enrollment => enrollment.User)
            .SingleAsync(enrollment => enrollment.CourseId == course.Id && enrollment.UserId == data.Workspace.Student.Id);
        switch (reason)
        {
            case "course draft": course.IsPublished = false; break;
            case "course deleted": course.IsDeleted = true; break;
            case "module draft": module.IsPublished = false; break;
            case "module deleted": module.IsDeleted = true; break;
            case "activity draft": activity.IsPublished = false; break;
            case "activity deleted": activity.IsDeleted = true; break;
            case "problem deleted": problem.IsDeleted = true; break;
            case "wrong type": activity.Type = ActivityType.Lesson; break;
            case "revoked": enrollment.IsDeleted = true; break;
            case "nonstudent enrollment": enrollment.Role = EnrollmentRole.TA; break;
            case "inactive student": enrollment.User.IsActive = false; break;
            default: throw new ArgumentOutOfRangeException(nameof(reason));
        }
        await db.SaveChangesAsync();

        foreach (var path in new[] { data.Detail, $"{data.Detail}/test-cases", $"{data.Detail}/compiler-profile",
            data.OwnResult, data.NestedResult(data.Problem) })
            await ExpectAsync(HttpStatusCode.NotFound, student.GetAsync(path));
        await ExpectAsync(HttpStatusCode.NotFound, PostAsync(student, data.Submit, token,
            new ProblemSubmissionRequest(api.Encode(data.Trusted.Id), "print(1)")));
    }

    [Fact]
    public async Task UnenrolledCallerAndMismatchedResourcesCannotReadSubmissions()
    {
        await using var data = await CreateFixtureAsync();
        using var student = await data.Workspace.LoginAsync(data.Workspace.Student);
        using var peer = await data.Workspace.LoginAsync(data.Workspace.Unenrolled);
        await ExpectAsync(HttpStatusCode.NotFound, peer.GetAsync(data.Detail));
        await ExpectAsync(HttpStatusCode.NotFound, peer.GetAsync(data.OwnResult));
        await ExpectAsync(HttpStatusCode.NotFound, student.GetAsync(data.NestedResult(data.OtherProblem)));
        await ExpectAsync(HttpStatusCode.NotFound,
            student.GetAsync($"/api/coding-problems/{api.Encode(data.Workspace.SecondActivity.Id)}"));
        await ExpectAsync(HttpStatusCode.BadRequest, student.GetAsync("/api/coding-problems/!!!"));

        await using (var db = await api.OpenDbAsync())
        {
            db.Enrollments.Add(new Enrollment { CourseId = data.Workspace.Course.Id, UserId = data.Workspace.Unenrolled.Id });
            await db.SaveChangesAsync();
        }

        await ExpectAsync(HttpStatusCode.OK, peer.GetAsync(data.Detail));
        await ExpectAsync(HttpStatusCode.NotFound, peer.GetAsync(data.OwnResult));
        await ExpectAsync(HttpStatusCode.NotFound, peer.GetAsync(data.NestedResult(data.Problem)));
    }

    [Fact]
    public async Task OwnResultSuppressesLegacyDiagnosticsAndHiddenFailureDetails()
    {
        await using var data = await CreateFixtureAsync();
        using var student = await data.Workspace.LoginAsync(data.Workspace.Student);
        using var response = await student.GetAsync(data.NestedResult(data.Problem));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadAsStringAsync();
        foreach (var restricted in new[] { "hidden-input", "hidden-expected", "hidden-stdout", "hidden-diagnostic",
            "legacy-stdout", "legacy-diagnostic", "private-compile-error", "RuntimeError", "TimeLimitExceeded", "memoryUsedKb",
            "executionTimeMs", "runCmd", "sourceFileName", "cross-problem-diagnostic" })
            Assert.DoesNotContain(restricted, body, StringComparison.OrdinalIgnoreCase);

        var result = await response.Content.ReadFromJsonAsync<ProblemSubmissionResponse>();
        Assert.Equal(api.Encode(data.Submission.Id), result!.Id);
        Assert.Equal(data.ActivitySqid, result.ActivityId);
        Assert.Equal("print(1)", result.SourceCode);
        Assert.Equal(api.Encode(data.Trusted.Id), result.CompilerProfile!.Id);
        Assert.Equal("Failed", result.Status);
        Assert.Null(result.Diagnostic);
        Assert.Equal("Failed", result.VisibleResults[0].Outcome);
        Assert.Null(result.VisibleResults[0].Stdout);
        Assert.Null(result.VisibleResults[0].RuntimeDiagnostic);
        Assert.Equal("safe\noutput", result.VisibleResults[1].Stdout);
        Assert.Equal("runtime-details", result.VisibleResults[1].RuntimeDiagnostic);
        Assert.Equal(new[] { "Failed", "Unevaluated" }, result.HiddenResults.Select(test => test.Outcome));
        using var json = JsonDocument.Parse(body);
        Assert.All(json.RootElement.GetProperty("hiddenResults").EnumerateArray(),
            test => Assert.Equal("outcome", Assert.Single(test.EnumerateObject()).Name));
    }

    [Fact]
    public async Task ValidateSubmitRequiresAntiforgeryAndDoesNotCreateAQueuedSubmission()
    {
        await using var data = await CreateFixtureAsync();
        using var student = await data.Workspace.LoginAsync(data.Workspace.Student);
        var request = new ProblemSubmissionRequest(api.Encode(data.Trusted.Id), "print('ready')");
        await ExpectAsync(HttpStatusCode.BadRequest, PostAsync(student, data.Submit, null, request), "antiforgery.invalid");
        var token = await TokenAsync(student);
        await ExpectAsync(HttpStatusCode.BadRequest, PostAsync(student, data.Submit, "invalid", request), "antiforgery.invalid");
        foreach (var profile in new[] { data.OtherProfile, data.Untrusted, data.Unsupported, data.Altered, data.Deleted })
            await ExpectAsync(HttpStatusCode.BadRequest, PostAsync(student, data.Submit, token,
                request with { ProfileId = api.Encode(profile.Id) }), "judge.invalid_profile");

        foreach (var source in new[] { null, " ", "a\0b" })
            await ExpectAsync(HttpStatusCode.BadRequest, PostAsync(student, data.Submit, token,
                request with { SourceCode = source }), "judge.invalid_source");
        await ExpectAsync(HttpStatusCode.BadRequest, PostAsync(student, data.Submit, token,
            request with { SourceCode = new string('é', 32769) }), "judge.source_too_large");
        await ExpectAsync(HttpStatusCode.ServiceUnavailable, PostAsync(student, data.Submit, token, request),
            "judge.execution_unavailable");

        await using var db = await api.OpenDbAsync();
        var rows = await db.ProblemSubmissions.IgnoreQueryFilters().Where(row => row.UserId == data.Workspace.Student.Id).ToListAsync();
        Assert.Equal(data.Submission.Id, Assert.Single(rows).Id);
    }

    [Theory]
    [InlineData(JudgePublicationOutcome.Confirmed, false, HttpStatusCode.Accepted, "Queued")]
    [InlineData(JudgePublicationOutcome.Ambiguous, false, HttpStatusCode.Accepted, "Queued")]
    [InlineData(JudgePublicationOutcome.Failed, false, HttpStatusCode.ServiceUnavailable, "SystemError")]
    [InlineData(JudgePublicationOutcome.Failed, true, HttpStatusCode.Accepted, "Running")]
    public async Task DurableSubmitReturnsOwnedLocationAndPersistedState(JudgePublicationOutcome outcome,
        bool claimBeforeReply, HttpStatusCode expected, string status)
    {
        await using var data = await CreateFixtureAsync();
        var publisher = new TestPublisher(async delivery =>
        {
            var lifecycle = new ProblemSubmissionLifecycle(api.DbFactory);
            if (claimBeforeReply)
                Assert.NotNull(await lifecycle.ClaimAsync(delivery.SubmissionId, delivery.DispatchToken, CancellationToken.None));
            return outcome;
        });
        using var host = api.WithPublisher(publisher);
        using var client = host.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(data.Workspace.Student.Email, WorkspaceData.Password));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            (await login.Content.ReadFromJsonAsync<LoginResponse>())!.Token);
        var token = await TokenAsync(client);
        var request = new ProblemSubmissionRequest(api.Encode(data.Trusted.Id), "print(1)");
        using var response = await PostAsync(client, data.Submit, token, request);
        Assert.Equal(expected, response.StatusCode);
        var receipt = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(status, receipt.GetProperty("status").GetString());
        if (expected == HttpStatusCode.ServiceUnavailable)
            Assert.Equal("judge.dispatch_failed", receipt.GetProperty("code").GetString());
        Assert.Equal(data.Submit + "/" + receipt.GetProperty("submissionId").GetString(), response.Headers.Location!.OriginalString);
        var result = await client.GetFromJsonAsync<ProblemSubmissionResponse>(response.Headers.Location);
        Assert.Equal(status, result!.Status);
        Assert.Equal(request.SourceCode, result.SourceCode);
        if (status == "Queued")
        {
            for (var i = 0; i < 5; i++)
                await ExpectAsync(HttpStatusCode.Conflict, PostAsync(client, data.Submit, token, request), "judge.active_submission");
            await ExpectAsync(HttpStatusCode.TooManyRequests, PostAsync(client, data.Submit, token, request));
        }
        Assert.Equal(1, publisher.Count);
    }

    [Fact]
    public async Task WindowGatesNewSubmissionsAndPreservesExistingWorkAndResults()
    {
        await using var data = await CreateFixtureAsync();
        using var owner = await data.Workspace.LoginAsync(data.Workspace.Owner);
        using var student = await data.Workspace.LoginAsync(data.Workspace.Student);
        using var outsider = await data.Workspace.LoginAsync(data.Workspace.Unenrolled);
        var ownerToken = await TokenAsync(owner);
        var studentToken = await TokenAsync(student);
        var ownerPath = "/api/coding-problems/instructor/" + data.ActivitySqid;
        var managed = (await owner.GetFromJsonAsync<ManagedCodingProblem>(ownerPath))!;
        Assert.Null(managed.AvailableFrom);
        Assert.Null(managed.AvailableUntil);
        await using var db = await api.OpenDbAsync();
        var now = await JudgeDatabaseClock.ReadUtcAsync(db, default);
        var request = new ProblemSubmissionRequest(api.Encode(data.Trusted.Id), "print(2)");
        var legacy = await student.GetStringAsync(data.OwnResult);
        JudgeSubmissionMessage? delivery = null;
        var publisher = new TestPublisher(message =>
        {
            delivery = message;
            return Task.FromResult(JudgePublicationOutcome.Confirmed);
        });
        using var testHost = api.WithPublisher(publisher);
        using var enabled = await api.LoginAsync(data.Workspace.Student.Email, WorkspaceData.Password, testHost.CreateClient());
        var enabledToken = await TokenAsync(enabled);

        async Task Schedule(DateTime? opens, DateTime? closes, string state)
        {
            using var result = await InstructorModuleManagementTests.JsonAsync(owner, HttpMethod.Put, ownerPath + "/availability",
                ownerToken, new { expectedRevision = managed.Revision, availableFrom = opens, availableUntil = closes });
            Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
            managed = (await result.Content.ReadFromJsonAsync<ManagedCodingProblem>())!;
            var detail = Assert.IsType<CodingProblemResponse>(await student.GetFromJsonAsync<CodingProblemResponse>(data.Detail));
            Assert.Equal(state, detail.AvailabilityState);
            Assert.Equal(managed.AvailableFrom, detail.AvailableFrom);
            Assert.Equal(managed.AvailableUntil, detail.AvailableUntil);
            Assert.Equal(DateTimeKind.Utc, detail.AvailabilityCheckedAt.Kind);
            Assert.NotEmpty(detail.ProblemStatementMarkdown);
            Assert.NotEmpty(detail.Examples);
            Assert.Contains(detail.CompilerProfiles, profile => profile.Id == request.ProfileId);
        }

        await Schedule(now.AddHours(1), null, "NotYetOpen");
        await ExpectAsync(HttpStatusCode.NotFound, outsider.GetAsync(data.Detail));
        await ExpectAsync(HttpStatusCode.NotFound, PostAsync(outsider, data.Submit, await TokenAsync(outsider), request),
            "judge.not_found");
        await ExpectAsync(HttpStatusCode.Conflict, PostAsync(student, data.Submit, studentToken, request), "judge.not_yet_open");
        await ExpectAsync(HttpStatusCode.Conflict, PostAsync(enabled, data.Submit, enabledToken, request), "judge.not_yet_open");
        await Schedule(null, now.AddHours(-1), "Closed");
        await ExpectAsync(HttpStatusCode.BadRequest, PostAsync(student, data.Submit, studentToken,
            request with { ProfileId = api.Encode(data.OtherProfile.Id) }), "judge.invalid_profile");
        await ExpectAsync(HttpStatusCode.Conflict, PostAsync(student, data.Submit, studentToken, request), "judge.closed");
        await ExpectAsync(HttpStatusCode.Conflict, PostAsync(enabled, data.Submit, enabledToken, request), "judge.closed");
        Assert.Equal(1, await db.ProblemSubmissions.CountAsync(row => row.UserId == data.Workspace.Student.Id));
        Assert.Equal(0, publisher.Count);
        Assert.Equal(legacy, await student.GetStringAsync(data.OwnResult));

        await Schedule(now.AddHours(-1), now.AddHours(1), "Open");
        await ExpectAsync(HttpStatusCode.ServiceUnavailable, PostAsync(student, data.Submit, studentToken, request),
            "judge.execution_unavailable");
        Assert.Equal(1, await db.ProblemSubmissions.CountAsync(row => row.UserId == data.Workspace.Student.Id));
        using var admitted = await PostAsync(enabled, data.Submit, enabledToken, request);
        Assert.Equal(HttpStatusCode.Accepted, admitted.StatusCode);
        var message = Assert.IsType<JudgeSubmissionMessage>(delivery);
        var receipt = admitted.Headers.Location!.OriginalString;

        await Schedule(null, now.AddHours(-1), "Closed");
        Assert.Equal("Queued", (await student.GetFromJsonAsync<ProblemSubmissionResponse>(receipt))!.Status);
        var lifecycle = new ProblemSubmissionLifecycle(api.DbFactory);
        var claim = Assert.IsType<JudgeClaim>(await lifecycle.ClaimAsync(message.SubmissionId, message.DispatchToken, default));
        await Schedule(now.AddHours(2), null, "NotYetOpen");
        Assert.Equal("Running", (await student.GetFromJsonAsync<ProblemSubmissionResponse>(receipt))!.Status);
        var outcomes = claim.Cases.Select(test => new JudgeCaseOutcome(test.Id, test.IsVisible,
            !test.IsVisible, "private output", "private diagnostic")).ToArray();
        Assert.True(await lifecycle.FinalizeAsync(message.SubmissionId, message.DispatchToken, SubmissionStatus.WrongAnswer, outcomes, default));
        var saved = await student.GetFromJsonAsync<ProblemSubmissionResponse>(receipt);
        Assert.Equal("Failed", saved!.Status);
        Assert.Equal(request.SourceCode, saved.SourceCode);
        Assert.All(saved.HiddenResults, item => Assert.Equal("Failed", item.Outcome));
        Assert.DoesNotContain("private output", await student.GetStringAsync(receipt));
        await ExpectAsync(HttpStatusCode.NotFound, outsider.GetAsync(receipt));
        Assert.Equal(legacy, await student.GetStringAsync(data.OwnResult));
        Assert.Equal(1, publisher.Count);
    }

    private sealed class TestPublisher(Func<JudgeSubmissionMessage, Task<JudgePublicationOutcome>> publish) : IJudgePublisher
    {
        public int Count { get; private set; }
        public Task<JudgePublicationOutcome> PublishAsync(JudgeSubmissionMessage message)
        {
            Count++;
            return publish(message);
        }
    }

    private static async Task ExpectAsync(HttpStatusCode status, Task<HttpResponseMessage> pending, string? errorCode = null)
    {
        using var response = await pending;
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {status}, got {response.StatusCode}: {body}");
        if (errorCode is not null)
        {
            using var error = JsonDocument.Parse(body);
            Assert.Equal(errorCode, error.RootElement.GetProperty("code").GetString());
        }
    }

    private static async Task<string> TokenAsync(HttpClient client)
    {
        var json = await client.GetFromJsonAsync<JsonElement>("/api/antiforgery/token");
        return json.GetProperty("token").GetString()!;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string? token, ProblemSubmissionRequest body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (token is not null)
            request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private async Task<Fixture> CreateFixtureAsync()
    {
        var data = new Fixture(api);
        try
        {
            await data.SeedAsync();
            return data;
        }
        catch
        {
            await data.DisposeAsync();
            throw;
        }
    }

    private sealed class Fixture(WorkspaceApiFactory api) : IAsyncDisposable
    {
        public WorkspaceData Workspace { get; } = new(api);
        public User Admin { get; private set; } = null!;
        public CodingProblem Problem { get; private set; } = null!;
        public CodingProblem OtherProblem { get; private set; } = null!;
        public Compiler Compiler { get; private set; } = null!;
        private Compiler cCompiler = null!;
        public CompilerProfile Trusted { get; private set; } = null!;
        public CompilerProfile Untrusted { get; private set; } = null!;
        public CompilerProfile OtherProfile { get; private set; } = null!;
        public CompilerProfile Unsupported { get; private set; } = null!;
        public CompilerProfile Altered { get; private set; } = null!;
        public CompilerProfile Deleted { get; private set; } = null!;
        public ProblemSubmission Submission { get; private set; } = null!;
        public string ActivitySqid => api.Encode(Problem.ActivityId);
        public string Detail => $"/api/coding-problems/{ActivitySqid}";
        public string Submit => $"/api/coding-submissions/{ActivitySqid}";
        public string OwnResult => $"/api/coding-submissions/{api.Encode(Submission.Id)}";
        public string NestedResult(CodingProblem problem) => $"/api/coding-submissions/{api.Encode(problem.ActivityId)}/{api.Encode(Submission.Id)}";

        public async Task SeedAsync()
        {
            await Workspace.SeedAsync();
            await using var db = await api.OpenDbAsync();
            Admin = new User { Email = $"coding-admin-{Guid.NewGuid():N}@example.test", FirstName = "Admin",
                LastName = "Coding", Role = UserRoles.Admin, PasswordHash = Workspace.Student.PasswordHash };
            Compiler = new Compiler { Id = Random.Shared.NextInt64(1L << 40, 1L << 45),
                Name = $"python-{Guid.NewGuid():N}", Language = ProgrammingLanguage.Python,
                SourceFileName = "main.py", ApplicationName = "python3" };
            cCompiler = new Compiler { Name = $"c-{Guid.NewGuid():N}", Language = ProgrammingLanguage.C,
                SourceFileName = "main.py", ApplicationName = "python3" };
            // Ensure the compiler ID and problem-profile ID are distinct in the test fixture.
            db.Compilers.AddRange(Compiler, cCompiler);
            db.Users.Add(Admin);
            await db.Courses.Where(course => course.Id == Workspace.Course.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(course => course.EnrollmentOpen, true));
            await db.SaveChangesAsync();

            Problem = MakeProblem("Coding", 30);
            OtherProblem = MakeProblem("Different coding problem", 40);
            Untrusted = AddProfile(Problem, Compiler, trusted: false);
            OtherProfile = AddProfile(OtherProblem, Compiler);
            Trusted = AddProfile(Problem, Compiler);
            Unsupported = AddProfile(Problem, cCompiler);
            Altered = AddProfile(Problem, Compiler, command: "disabled-command");
            Deleted = AddProfile(Problem, Compiler);
            Deleted.IsDeleted = true;
            var visible = AddCase(Problem, 0, "sample-input", "sample-expected", true);
            var hidden = AddCase(Problem, 1, "hidden-input", "hidden-expected", false);
            var secondVisible = AddCase(Problem, 2, "sample-2", "output-2", true);
            AddCase(Problem, 3, "hidden-input-2", "hidden-expected-2", false);
            var otherCase = AddCase(OtherProblem, 0, "other-input", "other-output", true);
            Submission = new ProblemSubmission { Problem = Problem, Profile = Trusted, UserId = Workspace.Student.Id,
                SubmittedCode = "print(1)", CompileError = "private-compile-error", Status = SubmissionStatus.RuntimeError };
            AddResult(visible, "legacy-stdout", "legacy-diagnostic", false);
            AddResult(hidden, "hidden-stdout", "hidden-diagnostic", true);
            AddResult(secondVisible, "safe\noutput", "runtime-details", true);
            AddResult(otherCase, "other-stdout", "cross-problem-diagnostic", true);
            db.CodingProblems.AddRange(Problem, OtherProblem);
            db.ProblemSubmissions.Add(Submission);
            await db.SaveChangesAsync();
        }

        private CodingProblem MakeProblem(string title, int order) => new()
        {
            Activity = new CourseActivity { ModuleId = Workspace.MainModule.Id, Type = ActivityType.Problem,
                IsPublished = true, Title = title, OrderIndex = order },
            ProblemStatementMarkdown = "Read and print.", FunctionSignature = "stdin/stdout"
        };

        private static CompilerProfile AddProfile(CodingProblem problem, Compiler compiler, bool trusted = true,
            string command = "python3 main.py")
        {
            var profile = new CompilerProfile { Compiler = compiler, Name = "Python 3", IsTrusted = trusted, RunCmd = command };
            problem.Profiles.Add(profile);
            return profile;
        }

        private static ProblemTestCase AddCase(CodingProblem problem, int order, string input, string output, bool visible)
        {
            var test = new ProblemTestCase { OrderIndex = order, Input = input, ExpectedOutput = output, IsVisible = visible };
            problem.TestCases.Add(test);
            return test;
        }

        private void AddResult(ProblemTestCase test, string output, string error, bool approved)
        {
            Submission.TestResults.Add(new ProblemTestResult { TestCase = test, IsAccepted = false, RuntimeOutput = output,
                RuntimeError = error, HasStudentDiagnostics = approved, ExecutionTimeMs = 12, MemoryUsedKb = 10 });
        }

        public async ValueTask DisposeAsync()
        {
            await using var db = await api.OpenDbAsync();
            if (Submission?.Id > 0)
            {
                await db.ProblemTestResults.IgnoreQueryFilters().Where(row => row.Submission.UserId == Workspace.Student.Id).ExecuteDeleteAsync();
                await db.ProblemSubmissions.IgnoreQueryFilters().Where(row => row.UserId == Workspace.Student.Id).ExecuteDeleteAsync();
            }
            await Workspace.DisposeAsync();
            if (Compiler?.Id > 0)
                await db.Compilers.Where(row => row.Id == Compiler.Id || row.Id == cCompiler.Id).ExecuteDeleteAsync();
            if (Admin?.Id > 0)
                await db.Users.Where(row => row.Id == Admin.Id).ExecuteDeleteAsync();
        }
    }
}
