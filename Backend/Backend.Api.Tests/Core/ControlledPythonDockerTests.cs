using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Backend.JudgeWorker.Types;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Services;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace Backend.Api.Tests.Core;

[Trait("Category", "ControlledDocker")]
[Collection("Controlled Docker")]
public sealed class ControlledPythonDockerTests(ITestOutputHelper output)
{
    [ControlledDockerFact]
    public async Task RunsOnlyTheReviewedProgramUnderTheProductionIsolationChecks()
    {
        var settings = SmokeSettings();
        var runner = new DockerRunner(settings, new TestLogger<DockerRunner>(output));
        var judge = new JudgeService(runner, settings, Options.Create(new JudgeLifecycleLimits()), new TestLogger<JudgeService>(output));
        var cases = new JudgeClaimCase[]
        {
            new(1, 0, true, "sum 2 3", "5"),
            new(2, 1, true, "sum 3 4", "8"),
            new(3, 2, true, "runtime", ""),
            new(4, 3, false, "hidden", ""),
            new(5, 4, true, "timeout", ""),
            new(6, 5, true, "output", ""),
            new(7, 6, true, "scratch", "fresh"),
            new(8, 7, true, "scratch", "fresh")
        };
        const string reviewedSource = """
            import os
            import sys
            import time

            # Read until stdin closes, as complete source programs may do.
            mode, *values = sys.stdin.read().split()
            if mode == "sum":
                print(sum(map(int, values)))
            elif mode == "runtime":
                raise ValueError("controlled failure")
            elif mode == "hidden":
                print("controlled hidden output")
                print("controlled hidden stderr", file=sys.stderr)
                sys.exit(1)
            elif mode == "timeout":
                time.sleep(3)
            elif mode == "output":
                os.write(1, b"x" * 32769)
            elif mode == "scratch":
                with open("/tmp/smoke-marker", "x", encoding="utf-8") as marker:
                    marker.write("case-private")
                print("fresh")
            """;
        var verdict = await judge.JudgeAsync(new JudgeClaim(1, reviewedSource, 1000, 128, cases),
            Stopwatch.GetTimestamp(), CancellationToken.None);
        Assert.True(verdict.Status == SubmissionStatus.WrongAnswer,
            $"Expected WrongAnswer, got {verdict.Status}. Completed {verdict.Outcomes.Count}/{cases.Length} cases. See test output for the execution stage.");
        Assert.Equal(new[] { true, false, false, false, false, false, true, true }, verdict.Outcomes.Select(row => row.Passed));
        Assert.Contains("exited with status", verdict.Outcomes[2].RuntimeDiagnostic);
        Assert.False(verdict.Outcomes[3].HasStudentDiagnostics);
        Assert.Null(verdict.Outcomes[3].Stdout);
        Assert.Contains("time limit", verdict.Outcomes[4].RuntimeDiagnostic);
        Assert.Contains("output limit", verdict.Outcomes[5].RuntimeDiagnostic);
        Assert.False(runner.IsQuarantined);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(settings.Value.WorkspaceRoot,
            $"vp-lms-python-{settings.Value.InstallationId:N}")));
    }

    [ControlledDockerFact]
    public async Task ChecksExactKernelMemoryBeforeReadiness()
    {
        var settings = SmokeSettings();
        var cli = new MemoryProbeCli();
        var runner = new DockerRunner(settings, new TestLogger<DockerRunner>(output), cli);
        using var job = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        const string source = "print(open('/sys/fs/cgroup/memory.max').read().strip())";
        await using (var workspace = await runner.OpenAsync(source, job.Token))
        {
            var matched = await workspace.RunAsync("", 64, TimeSpan.FromSeconds(1), job.Token);
            Assert.Equal(PythonCaseStatus.Exited, matched.Status);
            Assert.Equal(0, matched.ExitCode);
            Assert.Equal("67108864\n", matched.Stdout);
            Assert.False(matched.CleanupUnconfirmed);

            cli.TightenBeforeStart = true;
            var mismatch = await workspace.RunAsync("", 128, TimeSpan.FromSeconds(1), job.Token);
            Assert.True(cli.RejectedBeforeReadiness);
            Assert.Equal(PythonCaseStatus.InfrastructureError, mismatch.Status);
            Assert.False(mismatch.CleanupUnconfirmed);
        }
        Assert.False(runner.IsQuarantined);
    }

    // Fault injection at the test-only Docker boundary, after normal inspection.
    // Tighten both limits on this one owned container while keeping its 128 MiB argument.
    private sealed class MemoryProbeCli : IDockerCli
    {
        private readonly DockerCli cli = new();
        internal bool TightenBeforeStart { get; set; }
        internal bool RejectedBeforeReadiness { get; private set; }

        public Task<DockerReply> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
            cli.RunAsync(arguments, ct);

        public async Task<PythonCaseResult> AttachAsync(string id, string input, TimeSpan programLimit,
            int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job)
        {
            if (TightenBeforeStart)
            {
                var update = await cli.RunAsync(["update", "--memory", "64m", "--memory-swap", "64m", id], startup);
                Assert.Equal(0, update.ExitCode);
            }
            try
            {
                return await cli.AttachAsync(id, input, programLimit, stdoutBytes, stderrBytes, startup, job);
            }
            catch (JudgeInfrastructureException error) when (error.Message == "Trusted launcher rejected isolation (memory-limit).")
            {
                RejectedBeforeReadiness = true;
                throw;
            }
        }
    }

    private static IOptions<JudgeOptions> SmokeSettings() =>
        Options.Create(new JudgeOptions
        {
            WorkspaceRoot = Environment.GetEnvironmentVariable("VP_LMS_DOCKER_SMOKE_ROOT")!,
            PythonImageId = Environment.GetEnvironmentVariable("VP_LMS_DOCKER_SMOKE_IMAGE_ID")!,
            InstallationId = Guid.Parse(Environment.GetEnvironmentVariable("VP_LMS_DOCKER_SMOKE_INSTALLATION_ID")!)
        });

    [ControlledDockerFact]
    public async Task DiagnoseReviewedLauncherHandshake()
    {
        var settings = SmokeSettings();
        var runner = new DockerRunner(settings, new TestLogger<DockerRunner>(output), new ProbeCli(output));
        using var job = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using (var workspace = await runner.OpenAsync("print(input(), flush=True)", job.Token))
        {
            var result = await workspace.RunAsync("probe\n", 128, TimeSpan.FromSeconds(1), job.Token);
            Assert.False(result.CleanupUnconfirmed);
            Assert.Equal(PythonCaseStatus.Exited, result.Status);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("probe\n", result.Stdout);
        }
        Assert.False(runner.IsQuarantined);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(settings.Value.WorkspaceRoot,
            $"vp-lms-python-{settings.Value.InstallationId:N}")));
    }

    // Test-only observer for one literal echo program. The runner owns container creation,
    // inspection, removal and workspace cleanup exactly as in the acceptance test.
    private sealed class ProbeCli(ITestOutputHelper output) : IDockerCli
    {
        private readonly DockerCli cli = new();

        public Task<DockerReply> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
            cli.RunAsync(arguments, ct);

        public async Task<PythonCaseResult> AttachAsync(string id, string input, TimeSpan programLimit,
            int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job)
        {
            using var process = DockerCli.StartAttached(id);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(job, startup);
            var overflow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var ct = deadline.Token;
            var stderr = DockerCli.DrainAsync(process.StandardError.BaseStream, Math.Min(2048, stderrBytes), true, overflow, ct);
            Task<byte[]>? captured = null;
            var exchange = ExchangeAsync();
            try
            {
                await Task.WhenAny(exchange, overflow.Task).WaitAsync(ct);
                if (overflow.Task.IsCompleted)
                    throw new JudgeInfrastructureException("Controlled probe exceeded its capture limit.");
                return await exchange;
            }
            finally
            {
                try
                {
                    using var inspect = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    var state = await cli.RunAsync(["container", "inspect", "--format",
                        "{{.State.Status}} exit={{.State.ExitCode}} oom={{.State.OOMKilled}} engineError={{if .State.Error}}yes{{else}}no{{end}}", id], inspect.Token);
                    output.WriteLine($"Engine state before cleanup ({state.ExitCode}) {state.Stdout.Trim()}");
                }
                finally
                {
                    deadline.Cancel();
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                    try { await Task.WhenAll(stderr, exchange, (Task?)captured ?? Task.CompletedTask); }
                    catch { /* Preserve the original probe failure. */ }
                    if (stderr.IsCompletedSuccessfully)
                        output.WriteLine($"Controlled stderr {JsonSerializer.Serialize(Encoding.UTF8.GetString(await stderr))}");
                }
            }

            async Task<PythonCaseResult> ExchangeAsync()
            {
                var stdout = process.StandardOutput.BaseStream;
                await DockerCli.ExpectReadyAsync(stdout, ct);
                output.WriteLine("Trusted readiness frame received. Starting echo exchange.");
                deadline.CancelAfter(programLimit);
                captured = DockerCli.DrainAsync(stdout, stdoutBytes, true, overflow, ct);
                await DockerCli.WriteInputAsync(process.StandardInput.BaseStream, input, ct);
                await Task.WhenAll(process.WaitForExitAsync(ct), captured, stderr);
                output.WriteLine($"Attached CLI exited with {process.ExitCode}.");
                return new PythonCaseResult(PythonCaseStatus.Exited, process.ExitCode, Encoding.UTF8.GetString(await captured));
            }
        }
    }

    internal sealed class TestLogger<T>(ITestOutputHelper output) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Warning and < LogLevel.None;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                output.WriteLine($"{typeof(T).Name} {logLevel} {formatter(state, null)}");
        }
    }

    private sealed class ControlledDockerFactAttribute : FactAttribute
    {
        public ControlledDockerFactAttribute()
        {
            if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("VP_LMS_DOCKER_SMOKE") != "1")
                Skip = "Opt in on the isolated Linux judge host.";
        }
    }
}
