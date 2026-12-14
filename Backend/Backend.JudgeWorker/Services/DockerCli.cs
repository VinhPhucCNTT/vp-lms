using System.Diagnostics;
using System.Text;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Types;

namespace Backend.JudgeWorker.Services;

internal interface IDockerCli
{
    Task<DockerReply> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct);
    Task<PythonCaseResult> AttachAsync(string containerId, string input, TimeSpan programLimit,
        int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job);
    Task<PythonCaseResult> AttachNativeAsync(string containerId, string input, TimeSpan programLimit,
        int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job) =>
        throw new JudgeInfrastructureException("Native attach is unavailable.");
    Task<CompilerReply> CompileAsync(string containerId, CancellationToken startup, CancellationToken job) =>
        throw new JudgeInfrastructureException("Compiled attach is unavailable.");
}

internal sealed record DockerReply(int ExitCode, string Stdout);
internal enum CompilerTransportStatus { Exited, TimedOut, DiagnosticLimit }
internal sealed record CompilerReply(CompilerTransportStatus Status, int ExitCode = 0,
    byte[]? ArtifactFrame = null, string? Diagnostic = null);

internal sealed class DockerCli(TimeSpan? compileLimit = null) : IDockerCli
{
    internal const string ReadyLine = "VP_LMS_PYTHON_READY_V1\n";
    internal const string NativeReadyLine = "VP_LMS_NATIVE_READY_V1\n";
    internal const string NativeStartedLine = "VP_LMS_NATIVE_STARTED_V1\n";
    private const string FailurePrefix = "VP_LMS_PYTHON_FAIL_V1:";

    public async Task<DockerReply> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        using var process = Start(arguments, attach: false);
        using var finished = ct.Register(() => StopClient(process));
        var overflow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stdout = DrainAsync(process.StandardOutput.BaseStream, 64 * 1024, true, overflow, ct);
        var stderr = DrainAsync(process.StandardError.BaseStream, 16 * 1024, false, overflow, ct);
        var exited = process.WaitForExitAsync(ct);
        var done = Task.WhenAll(stdout, stderr, exited);
        try
        {
            await CompleteAsync(done, overflow.Task, ct, stdout, stderr, exited);
            return new DockerReply(process.ExitCode, Encoding.UTF8.GetString(await stdout));
        }
        finally
        {
            StopClient(process);
            Observe(done);
        }
    }

    public Task<PythonCaseResult> AttachAsync(string containerId, string input, TimeSpan programLimit,
        int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job) =>
        AttachCaseAsync(containerId, input, programLimit, stdoutBytes, stderrBytes, startup, job, native: false);

    public Task<PythonCaseResult> AttachNativeAsync(string containerId, string input, TimeSpan programLimit,
        int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job) =>
        AttachCaseAsync(containerId, input, programLimit, stdoutBytes, stderrBytes, startup, job, native: true);

    private async Task<PythonCaseResult> AttachCaseAsync(string containerId, string input, TimeSpan programLimit,
        int stdoutBytes, int stderrBytes, CancellationToken startup, CancellationToken job, bool native)
    {
        using var process = StartAttached(containerId);
        using var runtime = CancellationTokenSource.CreateLinkedTokenSource(job);
        var overflow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderr = DrainAsync(process.StandardError.BaseStream, stderrBytes, false, overflow, runtime.Token);
        var stream = process.StandardOutput.BaseStream;
        var ready = native ? ExpectNativeFrameAsync(stream, NativeReadyLine, startup) : ExpectReadyAsync(stream, startup);
        Task pending = Task.WhenAll(ready, stderr);
        try
        {
            var began = await Task.WhenAny(ready, overflow.Task).WaitAsync(startup);
            if (began != ready)
                throw new JudgeInfrastructureException("Docker attach exceeded its output limit before startup.");
            await ready;
            if (native && overflow.Task.IsCompleted)
                throw new JudgeInfrastructureException("Docker attach exceeded its output limit before native release.");

            runtime.CancelAfter(programLimit);
            var stdout = native ? ReadNativeOutputAsync(stream, stdoutBytes, overflow, runtime.Token)
                : DrainAsync(stream, stdoutBytes, true, overflow, runtime.Token);
            var inputWrite = native ? ReleaseNativeAsync(process.StandardInput.BaseStream, input, runtime.Token)
                : WriteInputAsync(process.StandardInput.BaseStream, input, runtime.Token);
            var exited = process.WaitForExitAsync(runtime.Token);
            pending = Task.WhenAll(stdout, stderr, inputWrite, exited);
            try
            {
                await CompleteAsync(pending, overflow.Task, runtime.Token, stdout, stderr, inputWrite, exited);
                return new PythonCaseResult(PythonCaseStatus.Exited, process.ExitCode, Encoding.UTF8.GetString(await stdout));
            }
            catch (OutputLimitException)
            {
                return new PythonCaseResult(PythonCaseStatus.OutputLimit);
            }
            catch (OperationCanceledException) when (!job.IsCancellationRequested)
            {
                return new PythonCaseResult(PythonCaseStatus.TimedOut);
            }
        }
        finally
        {
            runtime.Cancel();
            StopClient(process);
            Observe(pending);
        }
    }

    internal static async Task ExpectNativeFrameAsync(Stream stream, string expected, CancellationToken ct)
    {
        var bytes = new byte[expected.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            if (await stream.ReadAsync(bytes.AsMemory(i, 1), ct) == 0 || bytes[i] != expected[i])
                throw new JudgeInfrastructureException("The native launcher did not confirm readiness or executable load.");
        }
    }

    private static async Task<byte[]> ReadNativeOutputAsync(Stream stream, int limit, TaskCompletionSource overflow,
        CancellationToken ct)
    {
        await ExpectNativeFrameAsync(stream, NativeStartedLine, ct);
        return await DrainAsync(stream, limit, true, overflow, ct);
    }

    internal static async Task ReleaseNativeAsync(Stream stdin, string input, CancellationToken ct)
    {
        await stdin.WriteAsync("G"u8.ToArray(), ct);
        await stdin.FlushAsync(ct);
        await WriteInputAsync(stdin, input, ct);
    }

    internal static async Task<byte[]> DrainAsync(Stream stream, int limit, bool retain,
        TaskCompletionSource overflow, CancellationToken ct)
    {
        using var capture = retain ? new MemoryStream(Math.Min(limit, 4096)) : null;
        var buffer = new byte[Math.Min(limit + 1, 4096)];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit - total + 1)), ct);
            if (read == 0)
                return capture?.ToArray() ?? [];
            if (read > limit - total)
            {
                overflow.TrySetResult();
                return [];
            }

            capture?.Write(buffer, 0, read);
            total += read;
        }
    }

    public async Task<CompilerReply> CompileAsync(string containerId, CancellationToken startup, CancellationToken job)
    {
        using var process = StartAttached(containerId);
        using var runtime = CancellationTokenSource.CreateLinkedTokenSource(job);
        var artifactOverflow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var diagnosticOverflow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderr = DrainAsync(process.StandardError.BaseStream, JudgeOptions.CompileDiagnosticBytes, true,
            diagnosticOverflow, runtime.Token);
        var ready = ExpectReadyAsync(process.StandardOutput.BaseStream, startup);
        Task pending = Task.WhenAll(ready, stderr);
        try
        {
            if (await Task.WhenAny(ready, diagnosticOverflow.Task).WaitAsync(startup) != ready)
                throw new JudgeInfrastructureException("Compiler attach exceeded its output limit before readiness.");
            await ready;
            runtime.CancelAfter(compileLimit ?? JudgeOptions.CompileLimit);
            process.StandardInput.BaseStream.Dispose();
            var artifact = DrainAsync(process.StandardOutput.BaseStream, JudgeOptions.ArtifactBytes + CompiledArtifact.FrameBytes,
                true, artifactOverflow, runtime.Token);
            var exited = process.WaitForExitAsync(runtime.Token);
            pending = Task.WhenAll(artifact, stderr, exited);
            try
            {
                await CompleteAsync(pending, Task.WhenAny(artifactOverflow.Task, diagnosticOverflow.Task),
                    runtime.Token, artifact, stderr, exited);
                if (artifactOverflow.Task.IsCompleted || diagnosticOverflow.Task.IsCompleted)
                    throw new OutputLimitException();
                return new CompilerReply(CompilerTransportStatus.Exited, process.ExitCode, await artifact,
                    Encoding.UTF8.GetString(await stderr));
            }
            catch (OutputLimitException) when (diagnosticOverflow.Task.IsCompleted && !artifactOverflow.Task.IsCompleted)
            {
                return new CompilerReply(CompilerTransportStatus.DiagnosticLimit);
            }
            catch (OperationCanceledException) when (!job.IsCancellationRequested)
            {
                return new CompilerReply(CompilerTransportStatus.TimedOut);
            }
        }
        finally
        {
            runtime.Cancel();
            StopClient(process);
            Observe(pending);
        }
    }

    internal static async Task ExpectReadyAsync(Stream stdout, CancellationToken ct)
    {
        // The trusted launcher owns stdout up to this frame. Read no bytes of program output ahead of it.
        var frame = new byte[64];
        for (var index = 0; index < frame.Length; index++)
        {
            if (await stdout.ReadAsync(frame.AsMemory(index, 1), ct) == 0)
                throw new JudgeInfrastructureException(index == 0
                    ? "Docker attach stdout closed before the launcher frame."
                    : "Docker attach stdout closed during the launcher frame.");
            if (frame[index] != (byte)'\n')
                continue;

            var line = Encoding.ASCII.GetString(frame, 0, index + 1);
            if (line == ReadyLine)
                return;
            if (line.StartsWith(FailurePrefix, StringComparison.Ordinal))
            {
                var code = line[FailurePrefix.Length..^1];
                if (code is "identity" or "apparmor" or "seccomp-privileges" or "capabilities" or "read-only-mount"
                    or "network-or-socket" or "cpu-limit" or "swap-limit" or "pid-limit" or "memory-limit"
                    or "scratch-size" or "probe-error")
                    throw new JudgeInfrastructureException($"Trusted launcher rejected isolation ({code}).");
            }
            throw new JudgeInfrastructureException("Unrecognized launcher frame.");
        }

        throw new JudgeInfrastructureException("Launcher frame exceeded its length limit.");
    }

    internal static async Task WriteInputAsync(Stream stdin, string input, CancellationToken ct)
    {
        try
        {
            await stdin.WriteAsync(Encoding.UTF8.GetBytes(input), ct);
            await stdin.FlushAsync(ct);
        }
        catch (IOException)
        {
            // A program can exit without consuming its input. The engine's exit state is checked separately.
        }
        finally
        {
            stdin.Dispose();
        }
    }

    private static async Task CompleteAsync(Task done, Task overflow, CancellationToken ct, params Task[] operations)
    {
        var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var operation in operations)
            _ = operation.ContinueWith(task => failed.TrySetResult(task.Exception!), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        await Task.WhenAny(done, overflow, failed.Task).WaitAsync(ct);
        if (overflow.IsCompleted)
            throw new OutputLimitException();
        if (failed.Task.IsCompletedSuccessfully)
            throw new IOException("Docker input or output transport failed.", await failed.Task);
        await done;
    }

    internal static Process StartAttached(string containerId) =>
        Start(["start", "--attach", "--interactive", containerId], attach: true);

    private static Process Start(IReadOnlyList<string> arguments, bool attach)
    {
        var start = new ProcessStartInfo("/usr/bin/docker")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = attach, CreateNoWindow = true
        };
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin";
        start.Environment["HOME"] = "/nonexistent";
        start.ArgumentList.Add("--host");
        start.ArgumentList.Add("unix:///var/run/docker.sock");
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        return Process.Start(start) ?? throw new JudgeInfrastructureException("Could not start Docker CLI.");
    }

    private static void StopClient(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static void Observe(Task task) =>
        _ = task.ContinueWith(failed => _ = failed.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private sealed class OutputLimitException : IOException;
}
