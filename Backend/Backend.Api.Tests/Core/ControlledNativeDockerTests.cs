using System.Diagnostics;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Services;
using Backend.JudgeWorker.Types;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace Backend.Api.Tests.Core;

[Trait("Category", "ControlledDocker")]
[Collection("Controlled Docker")]
public sealed class ControlledNativeDockerTests(ITestOutputHelper output)
{
    private const string CSource = """
        #include <math.h>
        #include <stdio.h>
        int main(void) {
            double value;
            if (scanf("%lf", &value) != 1) return 1;
            printf("%.0f\n", sqrt(value));
            return 0;
        }
        """;

    private const string CppSource = """
        #include <cstdio>
        #include <iostream>
        #include <numeric>
        #include <vector>
        int main() {
            auto marker = std::fopen("/tmp/case-marker", "wx");
            if (!marker) return 1;
            std::fclose(marker);
            std::vector<int> numbers;
            for (int value; std::cin >> value;) numbers.push_back(value);
            std::cout << std::accumulate(numbers.begin(), numbers.end(), 0) << '\n';
        }
        """;

    [NativeDockerFact]
    public async Task CompilesEachLanguageOnceAndMeasuresEightFreshCppCases()
    {
        var settings = Settings();
        var cli = new ProbeCli();
        var runner = Runner(settings, cli);
        var judge = Judge(settings, runner);
        var c = await Run(judge, JudgeExecutionKind.C17, CSource, [new(1, 0, true, "49", "7")]);
        Assert.Equal(SubmissionStatus.Accepted, c.Status);
        ReportTransfer(cli);

        cli.Creates.Clear();
        cli.Transfers.Clear();
        var cases = Enumerable.Range(1, 8).Select(n => new JudgeClaimCase(n, n - 1, n == 1, $"10 {n}", $"{10 + n}")).ToArray();
        var started = Stopwatch.GetTimestamp();
        var cpp = await Run(judge, JudgeExecutionKind.Cpp17, CppSource, cases);
        output.WriteLine($"C++ compilation, artifact handoff, eight cases and cleanup took {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
        Assert.Equal(SubmissionStatus.Accepted, cpp.Status);
        Assert.Equal(8, cpp.Outcomes.Count(row => row.Passed));
        ReportTransfer(cli);
        Assert.Equal(9, cli.Creates.Count);
        Assert.Equal(9, cli.Creates.Select(args => args[Array.IndexOf(args, "--name") + 1]).Distinct().Count());
        Assert.Single(cli.Creates, args => args.Contains("main.cpp"));
        Assert.Equal(8, cli.Creates.Count(args => args[^1] == "run"));
        await AssertClean(settings, runner, cli);
    }

    [NativeDockerFact]
    public async Task DistinguishesSourceDiagnosticsCompileLimitsAndCaseLimits()
    {
        var settings = Settings();
        var cli = new ProbeCli();
        var runner = Runner(settings, cli);
        var judge = Judge(settings, runner);
        JudgeClaimCase[] cases = [new(1, 0, true, "", "")];
        var invalid = await Run(judge, JudgeExecutionKind.C17, "int main(void) { return unknown; }", cases);
        Assert.Equal(SubmissionStatus.CompilationError, invalid.Status);
        Assert.Contains("unknown", invalid.CompileDiagnostic);
        Assert.Empty(invalid.Outcomes);
        Assert.Single(cli.Creates);
        cli.Creates.Clear();
        var remapped = await Run(judge, JudgeExecutionKind.Cpp17, """
            #line 123 "student-name.cpp"
            #error Cannot allocate memory; Input/output error; internal compiler error
            """, cases);
        Assert.Equal(SubmissionStatus.CompilationError, remapped.Status);
        Assert.Contains("Cannot allocate memory", remapped.CompileDiagnostic);
        Assert.Empty(remapped.Outcomes);
        Assert.Single(cli.Creates);

        var warnings = string.Concat(Enumerable.Repeat("#warning controlled compiler diagnostic sweep\n", 400));
        var overflow = await Run(judge, JudgeExecutionKind.C17, warnings + "int main(void) { return 0; }", cases);
        Assert.Equal(SubmissionStatus.CompilationError, overflow.Status);
        Assert.Contains("diagnostic output limit", overflow.CompileDiagnostic);
        Assert.Empty(overflow.Outcomes);
        Assert.Equal(2, cli.Creates.Count);

        var shortDeadline = new ProbeCli(TimeSpan.FromTicks(1));
        var timeout = await Run(Judge(settings, Runner(settings, shortDeadline)), JudgeExecutionKind.Cpp17, CppSource, cases);
        Assert.Equal(SubmissionStatus.CompilationError, timeout.Status);
        Assert.Contains("time limit", timeout.CompileDiagnostic);
        Assert.Empty(timeout.Outcomes);
        Assert.Single(shortDeadline.Creates);

        var caseTimeout = await Run(judge, JudgeExecutionKind.C17, "int main(void) { for (;;) {} }", cases);
        Assert.Equal(SubmissionStatus.TimeLimitExceeded, caseTimeout.Status);
        Assert.Contains("time limit", Assert.Single(caseTimeout.Outcomes).RuntimeDiagnostic);
        var caseOverflow = await Run(judge, JudgeExecutionKind.C17, """
            #include <stdio.h>
            int main(void) { for (int i = 0; i < 40000; i++) putchar('x'); }
            """, cases);
        Assert.Equal(SubmissionStatus.RuntimeError, caseOverflow.Status);
        Assert.Contains("output limit", Assert.Single(caseOverflow.Outcomes).RuntimeDiagnostic);
        var stderrOverflow = await Run(judge, JudgeExecutionKind.C17, """
            #include <stdio.h>
            int main(void) { for (int i = 0; i < 20000; i++) fputc('x', stderr); }
            """, [new(1, 0, true, new string('x', 16000), "")]);
        Assert.Equal(SubmissionStatus.RuntimeError, stderrOverflow.Status);
        Assert.Contains("output limit", Assert.Single(stderrOverflow.Outcomes).RuntimeDiagnostic);
        var overlappingExit = await Run(judge, JudgeExecutionKind.C17, "int main(void) { return 42; }", cases);
        Assert.Equal(SubmissionStatus.RuntimeError, overlappingExit.Status);
        Assert.Contains("status 42", Assert.Single(overlappingExit.Outcomes).RuntimeDiagnostic);

        cli.DenyExecutableLoad = true;
        var loadFailure = await Run(judge, JudgeExecutionKind.C17, CSource, cases);
        Assert.True(cli.ExecutableLoadDenied);
        Assert.Equal(SubmissionStatus.SystemError, loadFailure.Status);
        Assert.Empty(loadFailure.Outcomes);
        await AssertClean(settings, runner, cli);
    }

    [NativeDockerFact]
    public async Task RejectsEffectiveLimitMismatchInBothStagesAndReconcilesInterruptedCompile()
    {
        var settings = Settings();
        var cli = new ProbeCli { TightenCompileMemory = true };
        var runner = Runner(settings, cli);
        var judge = Judge(settings, runner);
        JudgeClaimCase[] cases = [new(1, 0, true, "49", "7")];
        var compileMismatch = await Run(judge, JudgeExecutionKind.C17, CSource, cases);
        Assert.Equal(SubmissionStatus.SystemError, compileMismatch.Status);
        Assert.True(cli.CompileMemoryUpdated);
        Assert.Single(cli.Creates);
        Assert.Empty(compileMismatch.Outcomes);

        cli.TightenCompileMemory = false;
        cli.TightenRuntimeMemory = true;
        var runtimeMismatch = await Run(judge, JudgeExecutionKind.C17, CSource, cases);
        Assert.Equal(SubmissionStatus.SystemError, runtimeMismatch.Status);
        Assert.True(cli.RuntimeMemoryUpdated);
        Assert.Equal(3, cli.Creates.Count);
        Assert.Empty(runtimeMismatch.Outcomes);
        await AssertClean(settings, runner, cli);

        cli.TightenRuntimeMemory = false;
        cli.InterruptCompile = true;
        var interrupted = await Run(judge, JudgeExecutionKind.Cpp17, CppSource, cases);
        Assert.Equal(SubmissionStatus.SystemError, interrupted.Status);
        Assert.True(runner.IsQuarantined);
        var root = InstallationRoot(settings);
        Assert.Single(Directory.EnumerateFiles(root, "vp-lms-python-*"));
        Assert.Single((await Inventory(settings, cli)).Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));

        var recoveryCli = new ProbeCli();
        var restarted = Runner(settings, recoveryCli);
        await using (await restarted.OpenAsync("pass", CancellationToken.None))
        {
            Assert.Empty((await Inventory(settings, recoveryCli)).Stdout.Trim());
            Assert.Empty(Directory.EnumerateFiles(root, "vp-lms-python-*"));
        }
        await AssertClean(settings, restarted, recoveryCli);
    }

    private void ReportTransfer(ProbeCli cli)
    {
        var transfer = Assert.Single(cli.Transfers);
        Assert.NotNull(transfer.ArtifactFrame);
        Assert.InRange(transfer.ArtifactFrame.Length, 128, JudgeOptions.ArtifactBytes + CompiledArtifact.FrameBytes);
        output.WriteLine($"Verified binary transfer contained {transfer.ArtifactFrame.Length - CompiledArtifact.FrameBytes} artifact bytes.");
    }

    private static string InstallationRoot(IOptions<JudgeOptions> options) =>
        Path.Combine(options.Value.WorkspaceRoot, $"vp-lms-python-{options.Value.InstallationId:N}");

    private static Task<DockerReply> Inventory(IOptions<JudgeOptions> options, ProbeCli cli) =>
        cli.RunAsync(["ps", "--all", "--no-trunc", "--filter",
            $"label={DockerIsolation.Label}={options.Value.InstallationId:N}", "--format", "{{.ID}}"], CancellationToken.None);

    private static async Task AssertClean(IOptions<JudgeOptions> options, DockerRunner runner, ProbeCli cli)
    {
        Assert.False(runner.IsQuarantined);
        Assert.Empty(Directory.EnumerateFileSystemEntries(InstallationRoot(options)));
        var inventory = await Inventory(options, cli);
        Assert.Equal(0, inventory.ExitCode);
        Assert.Empty(inventory.Stdout.Trim());
    }

    private static IOptions<JudgeOptions> Settings()
    {
        var options = new JudgeOptions
        {
            WorkspaceRoot = Environment.GetEnvironmentVariable("VP_LMS_DOCKER_SMOKE_ROOT") ?? "",
            InstallationId = Guid.Parse(Environment.GetEnvironmentVariable("VP_LMS_DOCKER_SMOKE_INSTALLATION_ID") ?? ""),
            PythonImageId = Environment.GetEnvironmentVariable("VP_LMS_DOCKER_SMOKE_IMAGE_ID") ?? "",
            CompileImageId = Environment.GetEnvironmentVariable("VP_LMS_NATIVE_COMPILE_IMAGE_ID") ?? "",
            NativeRuntimeImageId = Environment.GetEnvironmentVariable("VP_LMS_NATIVE_RUNTIME_IMAGE_ID") ?? ""
        };
        Assert.True(options.ValidHostConfiguration && options.CompiledEnabled);
        return Options.Create(options);
    }

    private DockerRunner Runner(IOptions<JudgeOptions> settings, ProbeCli cli) =>
        new(settings, new ControlledPythonDockerTests.TestLogger<DockerRunner>(output), cli);

    private JudgeService Judge(IOptions<JudgeOptions> settings, DockerRunner runner) =>
        new(runner, settings, Options.Create(new JudgeLifecycleLimits()), new ControlledPythonDockerTests.TestLogger<JudgeService>(output));

    private static Task<JudgeResult> Run(JudgeService judge, JudgeExecutionKind kind, string source, JudgeClaimCase[] cases) =>
        judge.JudgeAsync(new JudgeClaim(1, source, 1000, 128, cases, ExecutionKind: kind),
            Stopwatch.GetTimestamp(), CancellationToken.None);

    private sealed class ProbeCli(TimeSpan? compileLimit = null) : IDockerCli
    {
        private readonly DockerCli cli = new(compileLimit);
        private string? interruptedId;
        public List<string[]> Creates { get; } = [];
        public List<CompilerReply> Transfers { get; } = [];
        public bool TightenCompileMemory { get; set; }
        public bool TightenRuntimeMemory { get; set; }
        public bool InterruptCompile { get; set; }
        public bool DenyExecutableLoad { get; set; }
        public bool ExecutableLoadDenied { get; private set; }
        public bool CompileMemoryUpdated { get; private set; }
        public bool RuntimeMemoryUpdated { get; private set; }

        public Task<DockerReply> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
        {
            if (arguments[0] == "create")
                Creates.Add(arguments.ToArray());
            if (arguments[0] == "rm" && arguments[^1] == interruptedId)
                throw new IOException("Simulated unavailable removal for the selected compile container.");
            return cli.RunAsync(arguments, ct);
        }

        public async Task<CompilerReply> CompileAsync(string id, CancellationToken startup, CancellationToken job)
        {
            if (TightenCompileMemory)
            {
                await Tighten(id, startup);
                CompileMemoryUpdated = true;
            }
            if (InterruptCompile)
            {
                using var attached = DockerCli.StartAttached(id);
                try
                {
                    await DockerCli.ExpectReadyAsync(attached.StandardOutput.BaseStream, startup);
                    interruptedId = id;
                    throw new IOException("Simulated lost compiler attachment after readiness.");
                }
                finally
                {
                    if (!attached.HasExited)
                        attached.Kill(entireProcessTree: true);
                    await attached.WaitForExitAsync(job);
                }
            }
            var result = await cli.CompileAsync(id, startup, job);
            Transfers.Add(result);
            return result;
        }

        public Task<PythonCaseResult> AttachAsync(string id, string input, TimeSpan programLimit,
            int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job) =>
            cli.AttachAsync(id, input, programLimit, stdoutBytes, stderrBytes, startup, job);

        public async Task<PythonCaseResult> AttachNativeAsync(string id, string input, TimeSpan programLimit,
            int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job)
        {
            if (TightenRuntimeMemory)
            {
                await Tighten(id, startup);
                RuntimeMemoryUpdated = true;
            }
            if (DenyExecutableLoad && OperatingSystem.IsLinux())
            {
                var mount = Creates[^1][Array.IndexOf(Creates[^1], "--mount") + 1];
                const string prefix = "type=bind,source=";
                var file = mount[prefix.Length..mount.IndexOf(",target=", StringComparison.Ordinal)];
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                ExecutableLoadDenied = true;
            }
            return await cli.AttachNativeAsync(id, input, programLimit, stdoutBytes, stderrBytes, startup, job);
        }

        private async Task Tighten(string id, CancellationToken ct)
        {
            var update = await cli.RunAsync(["update", "--memory", "64m", "--memory-swap", "64m", id], ct);
            Assert.Equal(0, update.ExitCode);
        }
    }

    private sealed class NativeDockerFactAttribute : FactAttribute
    {
        public NativeDockerFactAttribute()
        {
            if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("VP_LMS_NATIVE_DOCKER_SMOKE") != "1")
                Skip = "Opt in on the isolated Linux judge host.";
        }
    }
}
