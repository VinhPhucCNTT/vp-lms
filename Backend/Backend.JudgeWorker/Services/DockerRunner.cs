using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Types;
using Backend.Persistence.Judge;
using Microsoft.Extensions.Options;

namespace Backend.JudgeWorker.Services;

internal interface IDockerRunner
{
    Task<IPythonWorkspace> OpenAsync(string source, CancellationToken ct);
}

internal interface IPythonWorkspace : IAsyncDisposable
{
    Task<PythonCaseResult> RunAsync(string input, int memoryMb, TimeSpan programLimit, CancellationToken ct);
}

internal sealed class DockerRunner(IOptions<JudgeOptions> settings, ILogger<DockerRunner> logger) : IDockerRunner
{
    private static readonly Regex ContainerId = new("\\A[a-f0-9]{64}\\z", RegexOptions.CultureInvariant);
    private static readonly UnixFileMode WorkspaceMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const string HostLock = "/run/lock/vp-lms-python-judge/host.lock";

    private readonly JudgeOptions options = settings.Value;
    private readonly IDockerCli cli = new DockerCli();
    private int quarantined;
    internal bool IsQuarantined => Volatile.Read(ref quarantined) != 0;

    internal DockerRunner(IOptions<JudgeOptions> settings, ILogger<DockerRunner> logger, IDockerCli cli) : this(settings, logger)
        => this.cli = cli;

    public async Task<IPythonWorkspace> OpenAsync(string source, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() || !options.ValidHostConfiguration || IsQuarantined ||
            JudgeSource.Validate(source) != JudgeSourceValidation.Valid)
            throw new JudgeInfrastructureException("host-configuration: The dedicated Linux judge host is unavailable or quarantined.");

        FileStream? hostLock = null;
        string? workspace = null;
        var stage = "host-lock";
        try
        {
            EnsureRealDirectory(Path.GetDirectoryName(HostLock)!);
            if (!File.Exists(HostLock) || File.GetAttributes(HostLock).HasFlag(FileAttributes.ReparsePoint))
                throw new JudgeInfrastructureException("The judge host lock is missing, inaccessible or a symlink.");
            hostLock = new FileStream(HostLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            stage = "workspace-setup";
            var root = Path.Combine(Path.GetFullPath(options.WorkspaceRoot), $"vp-lms-python-{options.InstallationId:N}");
            EnsureRealDirectory(options.WorkspaceRoot);
            VerifyHostInstallation(hostLock, root);
            Directory.CreateDirectory(root, WorkspaceMode);
            EnsureRealDirectory(root);
            stage = "host-preflight";
            DockerIsolation.VerifyHost(await RequiredAsync(["info", "--format", "{{json .}}"], ct));
            stage = "reconciliation";
            using (var reconciliation = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                reconciliation.CancelAfter(JudgeOptions.CleanupBudget);
                await ReconcileAsync(root, reconciliation.Token);
            }
            stage = "image-preflight";
            DockerIsolation.VerifyImage(await RequiredAsync(
                ["image", "inspect", "--format", "{{json .}}", options.PythonImageId], ct), options.PythonImageId);

            stage = "source-preparation";
            workspace = Path.Combine(root, $"run-{Guid.NewGuid():N}");
            Directory.CreateDirectory(workspace, WorkspaceMode);
            var sourceFile = Path.Combine(workspace, TrustedCompilerProfiles.PythonSourceFile);
            await File.WriteAllTextAsync(sourceFile, source, new UTF8Encoding(false), ct);
            File.SetUnixFileMode(sourceFile, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            return new Workspace(this, root, workspace, sourceFile, hostLock);
        }
        catch (Exception error)
        {
            try
            {
                if (workspace is not null)
                    DeleteWorkspace(workspace);
            }
            catch
            {
                Quarantine("Python judge workspace cleanup failed.");
            }
            finally
            {
                hostLock?.Dispose();
            }
            throw new JudgeInfrastructureException($"{stage}: {SafeReason(error)}");
        }
    }

    internal async Task<PythonCaseResult> RunCaseAsync(string root, string sourceFile, string input, int memoryMb,
        TimeSpan programLimit, CancellationToken job)
    {
        if (IsQuarantined)
            return new PythonCaseResult(PythonCaseStatus.InfrastructureError);

        job.ThrowIfCancellationRequested();
        var name = $"vp-lms-python-{options.InstallationId:N}-{Guid.NewGuid():N}";
        var intent = Path.Combine(root, name);
        using (var marker = new FileStream(intent, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            marker.WriteByte(1);
            marker.Flush(flushToDisk: true);
        }

        string? id = null;
        var verdict = new PythonCaseResult(PythonCaseStatus.InfrastructureError);
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(job);
        startup.CancelAfter(options.StartupMilliseconds);
        var stage = "container-create";
        try
        {
            var created = await cli.RunAsync(DockerIsolation.CreateArguments(options, name, sourceFile, memoryMb), startup.Token);
            if (created.ExitCode == 0 && ContainerId.IsMatch(created.Stdout.Trim()))
            {
                id = created.Stdout.Trim();
                stage = "container-inspect";
                var config = await RequiredAsync(["container", "inspect", "--format", "{{json .}}", id], startup.Token);
                DockerIsolation.VerifyContainer(config, options, name, sourceFile, memoryMb);
                stage = "container-attach";
                verdict = await cli.AttachAsync(id, input, programLimit, options.StdoutBytes, options.StderrBytes, startup.Token, job);
                if (verdict.Status == PythonCaseStatus.Exited)
                {
                    stage = "container-exit-check";
                    await VerifyExitAsync(id, verdict.ExitCode, job);
                }
            }
            else
                throw new JudgeInfrastructureException("Docker did not confirm creation with a container ID.");
        }
        catch (Exception error)
        {
            logger.LogWarning("Python judge case stopped at {Stage} for {ContainerName}. Reason {Reason}", stage, name, SafeReason(error));
            verdict = new PythonCaseResult(PythonCaseStatus.InfrastructureError);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(JudgeOptions.CleanupBudget);
            try
            {
                var found = await InventoryAsync(cleanup.Token);
                if (found.TryGetValue(name, out var actual))
                {
                    if (id is not null && id != actual)
                        throw new JudgeInfrastructureException("Judge container identity changed during cleanup.");
                    await RemoveAsync(name, actual, cleanup.Token);
                }
                else
                {
                    throw new JudgeInfrastructureException("The Docker create or removal state could not be confirmed.");
                }
                File.Delete(intent);
            }
            catch
            {
                Quarantine("Python judge container cleanup could not be confirmed.");
                verdict = verdict with { CleanupUnconfirmed = true };
            }
        }
        return verdict;
    }

    private async Task VerifyExitAsync(string id, int exitCode, CancellationToken ct)
    {
        var json = await RequiredAsync(["container", "inspect", "--format", "{{json .State}}", id], ct);
        using var doc = JsonDocument.Parse(json);
        var state = doc.RootElement;
        if (state.GetProperty("Status").GetString() != "exited" ||
            state.GetProperty("ExitCode").GetInt32() != exitCode ||
            !string.IsNullOrEmpty(state.GetProperty("Error").GetString()))
            throw new JudgeInfrastructureException("Docker did not confirm the Python program exit.");
    }

    internal async Task ReconcileAsync(string root, CancellationToken ct)
    {
        var inventory = await InventoryAsync(ct);
        foreach (var marker in Directory.EnumerateFiles(root, "vp-lms-python-*"))
        {
            var name = Path.GetFileName(marker);
            if (!OwnedName(name) || !inventory.ContainsKey(name) || File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint))
                throw new JudgeInfrastructureException("An earlier Docker mutation is unconfirmed. Operator reconciliation is required.");
        }

        foreach (var (name, id) in inventory)
        {
            await RemoveAsync(name, id, ct);
            File.Delete(Path.Combine(root, name));
        }

        foreach (var workspace in Directory.EnumerateDirectories(root, "run-*"))
        {
            if (!Guid.TryParseExact(Path.GetFileName(workspace)[4..], "N", out _))
                throw new JudgeInfrastructureException("Unexpected judge workspace name.");
            DeleteWorkspace(workspace);
        }
    }

    private async Task<Dictionary<string, string>> InventoryAsync(CancellationToken ct)
    {
        var output = await RequiredAsync(["ps", "--all", "--no-trunc", "--filter",
            $"label={DockerIsolation.Label}={options.InstallationId:N}", "--format", "{{.ID}} {{.Names}}"], ct);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var entry = line.Split(' ');
            if (entry.Length != 2 || !ContainerId.IsMatch(entry[0]) || !OwnedName(entry[1]))
                throw new JudgeInfrastructureException("An installation label is attached to an unexpected Docker resource.");
            result.Add(entry[1], entry[0]);
        }
        return result;
    }

    private async Task RemoveAsync(string name, string id, CancellationToken ct)
    {
        await cli.RunAsync(["rm", "--force", id], ct);
        if ((await InventoryAsync(ct)).ContainsKey(name))
            throw new JudgeInfrastructureException("The judge container still appears in Docker inventory.");
        var byId = await RequiredAsync(["ps", "--all", "--no-trunc", "--filter", $"id={id}", "--format", "{{.ID}}"], ct);
        if (!string.IsNullOrWhiteSpace(byId))
            throw new JudgeInfrastructureException("The judge container ID still appears in Docker inventory.");
    }

    private bool OwnedName(string name)
    {
        var prefix = $"vp-lms-python-{options.InstallationId:N}-";
        return name.StartsWith(prefix, StringComparison.Ordinal) && Guid.TryParseExact(name[prefix.Length..], "N", out _);
    }

    private async Task<string> RequiredAsync(string[] args, CancellationToken ct)
    {
        var result = await cli.RunAsync(args, ct);
        if (result.ExitCode != 0)
            throw new JudgeInfrastructureException($"Docker {args[0]} failed.");
        return result.Stdout;
    }

    private static void EnsureRealDirectory(string path)
    {
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new JudgeInfrastructureException("The judge requires a real local directory tree.");
        }
    }

    private static void DeleteWorkspace(string workspace)
    {
        EnsureRealDirectory(workspace);
        var source = Path.Combine(workspace, TrustedCompilerProfiles.PythonSourceFile);
        if (File.Exists(source))
            File.Delete(source);
        Directory.Delete(workspace);
    }

    private void VerifyHostInstallation(FileStream hostLock, string root)
    {
        var expected = Encoding.UTF8.GetBytes($"{options.InstallationId:N}\n{root}\n");
        if (hostLock.Length == 0)
        {
            hostLock.Write(expected);
            hostLock.Flush(flushToDisk: true);
            return;
        }

        if (hostLock.Length != expected.Length)
            throw new JudgeInfrastructureException("This host is bound to a different installation or workspace.");
        var actual = new byte[expected.Length];
        hostLock.ReadExactly(actual);
        if (!actual.AsSpan().SequenceEqual(expected))
            throw new JudgeInfrastructureException("This host is bound to a different installation or workspace.");
    }

    private void Quarantine(string safeReason)
    {
        Volatile.Write(ref quarantined, 1);
        logger.LogError("{Reason} Installation {InstallationId} is blocked.", safeReason, options.InstallationId);
    }

    private static string SafeReason(Exception error) =>
        error is JudgeInfrastructureException ? error.Message : error.GetType().Name;

    private sealed class Workspace(DockerRunner owner, string root, string directory, string source, FileStream hostLock) : IPythonWorkspace
    {
        public Task<PythonCaseResult> RunAsync(string input, int memoryMb, TimeSpan programLimit, CancellationToken ct) =>
            owner.RunCaseAsync(root, source, input, memoryMb, programLimit, ct);

        public ValueTask DisposeAsync()
        {
            try
            {
                DeleteWorkspace(directory);
            }
            catch
            {
                owner.Quarantine("Python judge workspace cleanup failed.");
                throw new JudgeInfrastructureException("Python judge workspace cleanup failed.");
            }
            finally
            {
                hostLock.Dispose();
            }
            return ValueTask.CompletedTask;
        }
    }
}
