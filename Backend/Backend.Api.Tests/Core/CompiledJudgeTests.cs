using System.Buffers.Binary;
using System.Diagnostics;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Services;
using Backend.JudgeWorker.Types;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Backend.Api.Tests.Core;

public sealed class CompiledJudgeTests
{
    [Fact]
    public async Task NativeControlFramesKeepStudentOutputAndInputSeparate()
    {
        using var stdout = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(
            DockerCli.NativeReadyLine + DockerCli.NativeStartedLine + "student"));
        await DockerCli.ExpectNativeFrameAsync(stdout, DockerCli.NativeReadyLine, CancellationToken.None);
        await DockerCli.ExpectNativeFrameAsync(stdout, DockerCli.NativeStartedLine, CancellationToken.None);
        Assert.Equal((int)'s', stdout.ReadByte());

        using var failedLoad = new MemoryStream();
        await Assert.ThrowsAsync<JudgeInfrastructureException>(() =>
            DockerCli.ExpectNativeFrameAsync(failedLoad, DockerCli.NativeStartedLine, CancellationToken.None));
        using var stdin = new MemoryStream();
        await DockerCli.ReleaseNativeAsync(stdin, "Gstudent", CancellationToken.None);
        Assert.Equal("GGstudent", System.Text.Encoding.ASCII.GetString(stdin.ToArray()));
    }

    [Theory]
    [InlineData(ProgrammingLanguage.C)]
    [InlineData(ProgrammingLanguage.Cpp)]
    public void OnlyExactServerOwnedCompiledDefinitionsAreEligible(ProgrammingLanguage language)
    {
        var eligible = TrustedCompilerProfiles.Eligible.Compile();
        Assert.True(eligible(CompiledProfile(language)));
        var mutations = new Action<CompilerProfile>[]
        {
            profile => profile.IsTrusted = false,
            profile => profile.IsDeleted = true,
            profile => profile.Name = "other",
            profile => profile.Compiler.Name += "-other",
            profile => profile.Compiler.Version = "other",
            profile => profile.Compiler.Language = ProgrammingLanguage.Java,
            profile => profile.Compiler.ApplicationName = "/usr/bin/other",
            profile => profile.Compiler.SourceFileName = "other.c",
            profile => profile.CompileCmd += " -O3",
            profile => profile.RunCmd += " x"
        };
        foreach (var mutate in mutations)
        {
            var profile = CompiledProfile(language);
            mutate(profile);
            Assert.False(eligible(profile));
        }
    }

    internal static CompilerProfile CompiledProfile(ProgrammingLanguage language)
    {
        var c = language == ProgrammingLanguage.C;
        return new CompilerProfile
        {
            IsTrusted = true,
            Name = c ? TrustedCompilerProfiles.CProfileName : TrustedCompilerProfiles.CppProfileName,
            CompileCmd = c ? TrustedCompilerProfiles.CCompileCommand : TrustedCompilerProfiles.CppCompileCommand,
            RunCmd = TrustedCompilerProfiles.CompiledRunCommand,
            Compiler = new Compiler
            {
                Language = language, Version = TrustedCompilerProfiles.ToolchainVersion,
                Name = c ? TrustedCompilerProfiles.CCompilerName : TrustedCompilerProfiles.CppCompilerName,
                ApplicationName = c ? TrustedCompilerProfiles.CExecutable : TrustedCompilerProfiles.CppExecutable,
                SourceFileName = c ? TrustedCompilerProfiles.CSourceFile : TrustedCompilerProfiles.CppSourceFile
            }
        };
    }

    [Fact]
    public void HandoffRequiresOneCompleteBoundedStaticAmd64Executable()
    {
        var frame = ValidFrame();
        Assert.Equal(frame[4..], CompiledArtifact.Read(frame).ToArray());
        Assert.Throws<JudgeInfrastructureException>(() => CompiledArtifact.Read(frame[..^1]));
        Assert.Throws<JudgeInfrastructureException>(() => CompiledArtifact.Read([.. frame, 0]));
        var oversized = new byte[JudgeOptions.ArtifactBytes + CompiledArtifact.FrameBytes + 1];
        Assert.Throws<JudgeInfrastructureException>(() => CompiledArtifact.Read(oversized));

        foreach (var (position, mutation) in new (int Offset, byte Value)[]
        {
            (4, 0), (9, 2), (20, 3), (22, 183), (36, 0xff), (68, 3), (72, 0), (100, 0xff)
        })
        {
            var bad = frame.ToArray();
            bad[position] = mutation;
            Assert.Throws<JudgeInfrastructureException>(() => CompiledArtifact.Read(bad));
        }
    }

    private static byte[] ValidFrame()
    {
        var frame = new byte[128];
        BinaryPrimitives.WriteUInt32BigEndian(frame, 124);
        var elf = frame.AsSpan(4);
        elf[0] = 0x7f;
        "ELF"u8.CopyTo(elf[1..]);
        elf[4] = 2; // ELF64
        elf[5] = 1; // little endian
        elf[6] = 1; // version
        elf[16] = 2; // ET_EXEC
        elf[18] = 62; // EM_X86_64
        elf[20] = 1;
        elf[24] = 100; // entry lies in the executable segment
        elf[32] = 64;
        elf[52] = 64;
        elf[54] = 56;
        elf[56] = 1;
        elf[64] = 1; // PT_LOAD
        elf[68] = 5; // read and execute
        elf[96] = 124;
        elf[104] = 124;
        return frame;
    }

    [Theory]
    [InlineData((int)CompilerTransportStatus.TimedOut, 0, false, "time")]
    [InlineData((int)CompilerTransportStatus.DiagnosticLimit, 0, false, "diagnostic output")]
    [InlineData((int)CompilerTransportStatus.Exited, 137, true, "memory")]
    [InlineData((int)CompilerTransportStatus.Exited, 44, false, "memory")]
    [InlineData((int)CompilerTransportStatus.Exited, 41, false, "file size")]
    public void ConfirmedCompileLimitsAreCompilationErrors(int status, int exit, bool oom, string reason)
    {
        var error = Assert.Throws<JudgeCompilationException>(() => DockerRunner.ReadCompilation(
            new((CompilerTransportStatus)status, exit, []), oom));
        Assert.Contains(reason, error.Diagnostic);
    }

    [Fact]
    public void CompilerInfrastructureErrorsAreNotSourceErrors()
    {
        Assert.Throws<JudgeInfrastructureException>(() => DockerRunner.ReadCompilation(new(CompilerTransportStatus.Exited, 137, []), false));
        Assert.Throws<JudgeInfrastructureException>(() => DockerRunner.ReadCompilation(new(CompilerTransportStatus.Exited, 40, [1]), false));
        Assert.Throws<JudgeInfrastructureException>(() => DockerRunner.ReadCompilation(new(CompilerTransportStatus.Exited, 42, []), false));
        Assert.Throws<JudgeInfrastructureException>(() => DockerRunner.ReadCompilation(new(CompilerTransportStatus.Exited, 0, []), false));
        var error = Assert.Throws<JudgeCompilationException>(() => DockerRunner.ReadCompilation(
            new(CompilerTransportStatus.Exited, 40, [], "source:\u001b\u202e" + new string('x', 3000)), false));
        Assert.Equal(2046, error.Diagnostic.Length);
        Assert.DoesNotContain('\u001b', error.Diagnostic);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompileFailureHasNoOutcomesAndUpholdsTheWholeJobDeadline(bool cancelled)
    {
        using var cancellation = new CancellationTokenSource();
        var runner = new FailedCompilation(cancelled ? cancellation.Cancel : () => { });
        var judge = new JudgeService(runner, Options.Create(new JudgeOptions()), Options.Create(new JudgeLifecycleLimits()),
            NullLogger<JudgeService>.Instance);
        var verdict = await judge.JudgeAsync(new JudgeClaim(1, "int main(void){}", 1000, 128,
            [new JudgeClaimCase(1, 0, false, "private", "private")], ExecutionKind: JudgeExecutionKind.C17),
            Stopwatch.GetTimestamp(), cancellation.Token);
        Assert.Empty(verdict.Outcomes);
        Assert.Equal(cancelled ? SubmissionStatus.SystemError : SubmissionStatus.CompilationError, verdict.Status);
        Assert.Equal(cancelled ? null : "controlled error", verdict.CompileDiagnostic);
    }

    private sealed class FailedCompilation(Action beforeFailure) : IDockerRunner
    {
        public Task<IPythonWorkspace> OpenAsync(string source, CancellationToken ct) => throw new NotSupportedException();

        public Task<IPythonWorkspace> OpenAsync(string source, JudgeExecutionKind kind, CancellationToken ct)
        {
            Assert.Equal(JudgeExecutionKind.C17, kind);
            beforeFailure();
            throw new JudgeCompilationException("controlled error");
        }
    }
}
