using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Services;
using Backend.JudgeWorker.Types;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Backend.Api.Tests.Core;

public sealed class PythonJudgeTests
{
    [Theory]
    [InlineData(" a\r\nb\n ", "a\nb", true)]
    [InlineData("a\rb", "a\nb", false)]
    [InlineData("A", "a", false)]
    [InlineData("a  b", "a b", false)]
    [InlineData(" \t\r\n ", "", true)]
    public void ComparisonNormalizesCrLfAndTrimsOnlyTheEnds(string actual, string expected, bool equal) =>
        Assert.Equal(equal, JudgeService.OutputsEqual(actual, expected));

    [Fact]
    public void ArgumentsSpecifyTheSandboxAndFixedInterpreter()
    {
        var options = HostOptions();
        var arguments = DockerIsolation.CreateArguments(options, "owned-container", "/judge/private/main.py", 128);

        foreach (var flag in new[] { "--pull=never", "--interactive", "--network=none", "--read-only", "--cap-drop=ALL",
            "no-new-privileges=true", "apparmor=docker-default", "--cpus=1", "--pids-limit=32", "--ipc=none",
            "--cgroupns=private", "--log-driver=none", "10001:10001", "128m",
            "/tmp:rw,noexec,nosuid,nodev,size=16m,mode=1777",
            "type=bind,source=/judge/private/main.py,target=/submission/main.py,readonly" })
            Assert.Contains(flag, arguments);
        Assert.Equal(new[] { options.PythonImageId, "-I", "-B", "-u", "/usr/local/libexec/vp-lms-judge.py", "134217728" }, arguments[^6..]);
        Assert.DoesNotContain("--tty", arguments);
        Assert.DoesNotContain("--privileged", arguments);
        Assert.Single(arguments, value => value == "--mount");
    }

    [Fact]
    public async Task BoundedDrainsCountBytesAndDiscardUnretainedStderr()
    {
        var overflow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stdout = new MemoryStream([0xc3, 0xa9]);
        using var stderr = new MemoryStream([1, 2, 3]);
        var captured = await Task.WhenAll(DockerCli.DrainAsync(stdout, 2, true, overflow, CancellationToken.None),
            DockerCli.DrainAsync(stderr, 3, false, overflow, CancellationToken.None));

        Assert.Equal(new byte[] { 0xc3, 0xa9 }, captured[0]);
        Assert.Empty(captured[1]);
        Assert.False(overflow.Task.IsCompleted);
        using var oversized = new MemoryStream([1, 2, 3, 4]);
        Assert.Empty(await DockerCli.DrainAsync(oversized, 3, false, overflow, CancellationToken.None));
        Assert.True(overflow.Task.IsCompleted);
    }

    // Capability fields from the isolated Ubuntu VM's Docker Engine 29.10.1 info response.
    private const string UbuntuHost = """
        {"OSType":"linux","CgroupVersion":"2",
         "SecurityOptions":["name=apparmor,profile=default","name=seccomp,profile=builtin","name=cgroupns"],
         "MemoryLimit":true,"SwapLimit":true,"PidsLimit":true,"CpuCfsQuota":true}
        """;

    [Fact]
    public void UbuntuEngineMetadataPassesCompleteHostValidation() => DockerIsolation.VerifyHost(UbuntuHost);

    [Theory]
    [InlineData("OSType")]
    [InlineData("CgroupVersion")]
    [InlineData("SecurityOptions")]
    [InlineData("MemoryLimit")]
    [InlineData("SwapLimit")]
    [InlineData("PidsLimit")]
    [InlineData("CpuCfsQuota")]
    public void MissingHostMetadataNamesTheRequiredField(string field)
    {
        var host = System.Text.Json.Nodes.JsonNode.Parse(UbuntuHost)!.AsObject();
        Assert.True(host.Remove(field));
        var error = Assert.Throws<JudgeInfrastructureException>(() => DockerIsolation.VerifyHost(host.ToJsonString()));
        Assert.Contains(field, error.Message);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("\"true\"")]
    [InlineData("null")]
    public void InvalidQuotaCannotBeOverriddenByAnAlternateSpelling(string value)
    {
        var host = System.Text.Json.Nodes.JsonNode.Parse(UbuntuHost)!.AsObject();
        host["CpuCfsQuota"] = System.Text.Json.Nodes.JsonNode.Parse(value);
        host["CPUCfsQuota"] = true;
        Assert.Throws<JudgeInfrastructureException>(() => DockerIsolation.VerifyHost(host.ToJsonString()));
        host["CpuCfsQuota"] = true;
        host["CPUCfsQuota"] = System.Text.Json.Nodes.JsonNode.Parse(value);
        Assert.Throws<JudgeInfrastructureException>(() => DockerIsolation.VerifyHost(host.ToJsonString()));
    }

    [Fact]
    public void MissingAppArmorFailsHostPreflightEvenWithSeccompAndCgroups()
    {
        const string host = """
            {"OSType":"linux","CgroupVersion":"2","SecurityOptions":["name=seccomp,profile=builtin","name=cgroupns"],
             "MemoryLimit":true,"SwapLimit":true,"PidsLimit":true,"CPUCfsQuota":true}
            """;
        Assert.Throws<JudgeInfrastructureException>(() => DockerIsolation.VerifyHost(host));
        DockerIsolation.VerifyHost(host.Replace("name=cgroupns", "name=apparmor"));
        DockerIsolation.VerifyHost(host.Replace("name=cgroupns", "name=apparmor,profile=default"));
        Assert.Throws<JudgeInfrastructureException>(() =>
            DockerIsolation.VerifyHost(host.Replace("name=cgroupns", "name=apparmor,profile=unconfined")));
        Assert.Throws<JudgeInfrastructureException>(() => DockerIsolation.VerifyHost(
            host.Replace("name=cgroupns", "name=apparmor,profile=default").Replace("profile=builtin", "profile=unconfined")));
    }

    [Fact]
    public void ImageIdentityAndExpectedUserAreRequired()
    {
        var id = HostOptions().PythonImageId;
        var document = $$$$"""
            {"Id":"{{{{id}}}}","Os":"linux","Config":{"User":"10001:10001","Volumes":null,
            "Labels":{"org.vp-lms.python-judge.recipe":"restricted-python-v3"}}}
            """;
        DockerIsolation.VerifyImage(document, id);
        Assert.Throws<JudgeInfrastructureException>(() =>
            DockerIsolation.VerifyImage(document.Replace("restricted-python-v3", "restricted-python-v2"), id));
        Assert.Throws<JudgeInfrastructureException>(() => DockerIsolation.VerifyImage(document, "sha256:other"));
        Assert.Throws<JudgeInfrastructureException>(() => DockerIsolation.VerifyImage(document.Replace("10001:10001", "0"), id));
        DockerIsolation.VerifyImage(document.Replace("\"Volumes\":null,", ""), id);
        DockerIsolation.VerifyImage(document.Replace("\"Volumes\":null", "\"Volumes\":{}"), id);
        Assert.Throws<JudgeInfrastructureException>(() =>
            DockerIsolation.VerifyImage(document.Replace("\"Volumes\":null", "\"Volumes\":{\"/data\":{}}"), id));
    }

    [Theory]
    [InlineData("VP_LMS_PYTHON_FAIL_V1:apparmor\n", "Trusted launcher rejected isolation (apparmor).")]
    [InlineData("VP_LMS_PYTHON_FAIL_V1:probe-error\n", "Trusted launcher rejected isolation (probe-error).")]
    [InlineData("VP_LMS_PYTHON_FAIL_V1:private-value\n", "Unrecognized launcher frame.")]
    [InlineData("private-value", "Docker attach stdout closed during the launcher frame.")]
    public async Task LauncherReportsOnlyAllowlistedFailureCodes(string frame, string expected)
    {
        using var stdout = new MemoryStream(Encoding.ASCII.GetBytes(frame));
        var error = await Assert.ThrowsAsync<JudgeInfrastructureException>(() =>
            DockerCli.ExpectReadyAsync(stdout, CancellationToken.None));
        Assert.Equal(expected, error.Message);
    }

    [Theory]
    [InlineData("", "Docker attach stdout closed before the launcher frame.")]
    [InlineData("VP_LMS_PYTHON_READY", "Docker attach stdout closed during the launcher frame.")]
    [InlineData("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx", "Launcher frame exceeded its length limit.")]
    public async Task ClosingAttachPipeRejectsIncompleteFrames(string prefix, string reason)
    {
        var pipe = new Pipe();
        await using var stdout = pipe.Reader.AsStream();
        var ready = DockerCli.ExpectReadyAsync(stdout, CancellationToken.None);
        await pipe.Writer.WriteAsync(Encoding.ASCII.GetBytes(prefix));
        await pipe.Writer.CompleteAsync();
        Assert.Equal(reason, (await Assert.ThrowsAsync<JudgeInfrastructureException>(() => ready)).Message);
    }

    [Fact]
    public async Task FragmentedAttachPipePreservesOutputAfterReadiness()
    {
        var pipe = new Pipe();
        await using var stdout = pipe.Reader.AsStream();
        var ready = DockerCli.ExpectReadyAsync(stdout, CancellationToken.None);
        await pipe.Writer.WriteAsync("VP_LMS_"u8.ToArray());
        Assert.False(ready.IsCompleted);
        await pipe.Writer.WriteAsync("PYTHON_READY_V1\nOK"u8.ToArray());
        await pipe.Writer.CompleteAsync();
        await ready;
        using var reader = new StreamReader(stdout);
        Assert.Equal("OK", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task LauncherReadinessLeavesProgramOutputUnread()
    {
        using var stdout = new MemoryStream(Encoding.ASCII.GetBytes(DockerCli.ReadyLine + "case output"));
        await DockerCli.ExpectReadyAsync(stdout, CancellationToken.None);
        Assert.Equal(DockerCli.ReadyLine.Length, stdout.Position);
    }

    [Fact]
    public async Task ConcurrentPipeReadsRemainCancellableWhenInputStopsArriving()
    {
        var stdout = new Pipe();
        var stderr = new Pipe();
        using var stdoutStream = stdout.Reader.AsStream();
        using var stderrStream = stderr.Reader.AsStream();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var overflow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = DockerCli.DrainAsync(stdoutStream, 16, true, overflow, cancel.Token);
        var error = DockerCli.DrainAsync(stderrStream, 16, false, overflow, cancel.Token);
        await stderr.Writer.WriteAsync(new byte[] { 10 }, cancel.Token);
        await stderr.Writer.CompleteAsync();
        Assert.Empty(await error);
        Assert.False(output.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => output);
        await stdout.Writer.CompleteAsync();
    }

    [Fact]
    public async Task CaseFailuresContinueAndOnlyVisibleStudentDiagnosticsAreReturned()
    {
        var runner = new StubWorkspace((index, _) => Task.FromResult(index switch
        {
            1 => new PythonCaseResult(PythonCaseStatus.Exited, 1, "hidden data"),
            2 => new PythonCaseResult(PythonCaseStatus.OutputLimit),
            3 => new PythonCaseResult(PythonCaseStatus.TimedOut),
            4 => new PythonCaseResult(PythonCaseStatus.Exited, 1, new string('x', 2100) + "\u001b"),
            _ => new PythonCaseResult(PythonCaseStatus.Exited, 0, "ok\r\n")
        }));

        var result = await Service(runner).JudgeAsync(Claim(5), Stopwatch.GetTimestamp(), CancellationToken.None);
        Assert.Equal(SubmissionStatus.RuntimeError, result.Status);
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, result.Outcomes.Select(outcome => outcome.TestCaseId));
        var hidden = result.Outcomes[0];
        Assert.False(hidden.HasStudentDiagnostics);
        Assert.Null(hidden.Stdout);
        Assert.Null(hidden.RuntimeDiagnostic);
        Assert.Contains("output limit", result.Outcomes[1].RuntimeDiagnostic);
        Assert.Contains("time limit", result.Outcomes[2].RuntimeDiagnostic);
        Assert.Equal(2048, result.Outcomes[3].Stdout!.Length);
        Assert.Equal("The Python program exited with status 1.", result.Outcomes[3].RuntimeDiagnostic);
        Assert.True(result.Outcomes[4].Passed);
        Assert.True(runner.Disposed);
        Assert.True(JudgeVerdict.IsConsistent(result.Status, 5, result.Outcomes));
    }

    [Fact]
    public async Task InfrastructureFailurePreservesOnlyCompletedOutcomes()
    {
        var runner = new StubWorkspace((index, _) => Task.FromResult(index == 1
            ? new PythonCaseResult(PythonCaseStatus.Exited, 0, "wrong")
            : new PythonCaseResult(PythonCaseStatus.InfrastructureError, Stdout: "private engine message")));
        var result = await Service(runner).JudgeAsync(Claim(3), Stopwatch.GetTimestamp(), CancellationToken.None);
        Assert.Equal(SubmissionStatus.SystemError, result.Status);
        Assert.Equal(1, Assert.Single(result.Outcomes).TestCaseId);
        Assert.True(runner.Disposed);
        Assert.True(JudgeVerdict.IsConsistent(result.Status, 3, result.Outcomes));
    }

    [Fact]
    public async Task WholeJobCancellationLeavesTheInterruptedCaseUnevaluated()
    {
        var runner = new StubWorkspace(async (index, ct) =>
        {
            if (index == 1)
                return new PythonCaseResult(PythonCaseStatus.Exited, 0, "ok");
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new PythonCaseResult(PythonCaseStatus.Exited);
        });
        var result = await Service(runner, new JudgeOptions { JobMilliseconds = 150 })
            .JudgeAsync(Claim(3), Stopwatch.GetTimestamp(), CancellationToken.None);
        Assert.Equal(SubmissionStatus.SystemError, result.Status);
        Assert.True(Assert.Single(result.Outcomes).Passed);
        Assert.True(runner.Disposed);
    }

    [Fact]
    public async Task InvalidSourceAndInsufficientRemainingLeaseNeverOpenDocker()
    {
        var runner = new StubWorkspace((_, _) => throw new InvalidOperationException());
        var service = Service(runner);
        var invalid = await service.JudgeAsync(Claim(1) with { SourceCode = "a\0b" }, Stopwatch.GetTimestamp(), CancellationToken.None);
        var expired = await service.JudgeAsync(Claim(1), Stopwatch.GetTimestamp() - 44 * Stopwatch.Frequency, CancellationToken.None);

        Assert.Equal(SubmissionStatus.SystemError, invalid.Status);
        Assert.Equal(SubmissionStatus.SystemError, expired.Status);
        Assert.False(runner.Opened);
    }

    [Fact]
    public async Task CleanupFailureOverridesAnOtherwiseAcceptedVerdict()
    {
        var runner = new StubWorkspace((_, _) => Task.FromResult(new PythonCaseResult(PythonCaseStatus.Exited, 0, "ok")))
            { FailCleanup = true };
        var result = await Service(runner).JudgeAsync(Claim(1), Stopwatch.GetTimestamp(), CancellationToken.None);
        Assert.Equal(SubmissionStatus.SystemError, result.Status);
        Assert.True(Assert.Single(result.Outcomes).Passed);
    }

    [Fact]
    public async Task AbandonedResourcesAreMatchedByInstallationAndVerifiedAfterRemoval()
    {
        var options = HostOptions();
        var owned = $"vp-lms-python-{options.InstallationId:N}-{Guid.NewGuid():N}";
        var fake = new CleanupCli(owned);
        var runner = new DockerRunner(Options.Create(options), NullLogger<DockerRunner>.Instance, fake);
        var root = Directory.CreateTempSubdirectory("vp-python-test-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, owned), "intent");
            var workspace = root.CreateSubdirectory($"run-{Guid.NewGuid():N}");
            await File.WriteAllTextAsync(Path.Combine(workspace.FullName, TrustedCompilerProfiles.CppSourceFile), "source");
            await File.WriteAllBytesAsync(Path.Combine(workspace.FullName, CompiledArtifact.FileName), [0x7f]);
            await runner.ReconcileAsync(root.FullName, CancellationToken.None);
            Assert.Empty(root.EnumerateFileSystemInfos());
            Assert.Single(fake.Commands, args => args[0] == "rm");
            Assert.Equal(new[] { "rm", "--force", CleanupCli.Id }, fake.Commands.Single(args => args[0] == "rm"));
            Assert.Contains(fake.Commands, args => args.Contains($"id={CleanupCli.Id}"));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task AmbiguousCreateQuarantinesAndSurvivesARestart()
    {
        var options = HostOptions();
        var fake = new CleanupCli(null);
        var runner = new DockerRunner(Options.Create(options), NullLogger<DockerRunner>.Instance, fake);
        var root = Directory.CreateTempSubdirectory("vp-python-test-");
        try
        {
            var result = await runner.RunCaseAsync(root.FullName, "/judge/main.py", "", 128,
                TimeSpan.FromSeconds(1), CancellationToken.None);
            Assert.Equal(PythonCaseStatus.InfrastructureError, result.Status);
            Assert.True(runner.IsQuarantined);
            Assert.Single(root.EnumerateFiles());
            await runner.RunCaseAsync(root.FullName, "/judge/main.py", "", 128, TimeSpan.FromSeconds(1), CancellationToken.None);
            Assert.Single(fake.Commands, args => args[0] == "create");

            var restarted = new DockerRunner(Options.Create(options), NullLogger<DockerRunner>.Instance, fake);
            await Assert.ThrowsAsync<JudgeInfrastructureException>(() => restarted.ReconcileAsync(root.FullName, CancellationToken.None));
            Assert.DoesNotContain(fake.Commands, args => args[0] == "rm");
        }
        finally { root.Delete(recursive: true); }
    }

    private static JudgeOptions HostOptions() => new() { InstallationId = Guid.NewGuid(), PythonImageId = $"sha256:{new string('a', 64)}" };
    private static JudgeClaim Claim(int count) => new(1, "print('ok')", 1000, 128,
        Enumerable.Range(1, count).Select(index => new JudgeClaimCase(index, index, index != 1, "input", "ok")).ToArray());
    private static JudgeService Service(StubWorkspace runner, JudgeOptions? options = null) =>
        new(runner, Options.Create(options ?? new JudgeOptions()), Options.Create(new JudgeLifecycleLimits()), NullLogger<JudgeService>.Instance);

    private sealed class StubWorkspace(Func<int, CancellationToken, Task<PythonCaseResult>> run) : IDockerRunner, IPythonWorkspace
    {
        private int index;
        public bool Opened { get; private set; }
        public bool Disposed { get; private set; }
        public bool FailCleanup { get; init; }
        public Task<IPythonWorkspace> OpenAsync(string source, CancellationToken ct)
        {
            Opened = true;
            return Task.FromResult<IPythonWorkspace>(this);
        }
        public Task<PythonCaseResult> RunAsync(string input, int memoryMb, TimeSpan programLimit, CancellationToken ct) => run(++index, ct);
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            if (FailCleanup)
                throw new JudgeInfrastructureException("test cleanup failure");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CleanupCli(string? owned) : IDockerCli
    {
        public static readonly string Id = new('b', 64);
        public List<string[]> Commands { get; } = [];
        private bool exists = owned is not null;
        public Task<DockerReply> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Commands.Add(arguments.ToArray());
            switch (arguments[0])
            {
                case "create": throw new IOException("simulated lost Docker reply");
                case "rm": exists = false; break;
                case "ps" when exists: return Task.FromResult(new DockerReply(0, $"{Id} {owned}\n"));
            }
            return Task.FromResult(new DockerReply(0, ""));
        }
        public Task<PythonCaseResult> AttachAsync(string containerId, string input, TimeSpan programLimit,
            int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job) =>
            throw new InvalidOperationException("No real source can run through this substitute.");
    }
}
