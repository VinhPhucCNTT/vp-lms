using System.Text.RegularExpressions;

namespace Backend.JudgeWorker.Configuration;

public sealed class JudgeOptions
{
    public string WorkspaceRoot { get; init; } = "";
    public string PythonImageId { get; init; } = "";
    public string CompileImageId { get; init; } = "";
    public string NativeRuntimeImageId { get; init; } = "";
    public Guid InstallationId { get; init; }
    public int MemoryCeilingMb { get; init; } = 256;
    public int StdoutBytes { get; init; } = 32 * 1024;
    public int StderrBytes { get; init; } = 16 * 1024;
    public int MaxProgramMilliseconds { get; init; } = 2000;
    public int StartupMilliseconds { get; init; } = 5000;
    public int JobMilliseconds { get; init; } = 30_000;

    internal static readonly TimeSpan CleanupBudget = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan FinalizationReserve = TimeSpan.FromSeconds(3);
    internal static readonly TimeSpan CompileLimit = TimeSpan.FromSeconds(5);
    internal const int CompileMemoryMb = 384;
    internal const int CompileDiagnosticBytes = 16 * 1024;
    internal const int ArtifactBytes = 4 * 1024 * 1024;
    internal bool CompiledEnabled => CompileImageId.Length != 0 && NativeRuntimeImageId.Length != 0;

    internal bool ValidLimits => MemoryCeilingMb is >= 32 and <= 1024 &&
        StdoutBytes is >= 1 and <= 32 * 1024 && StderrBytes is >= 1 and <= 16 * 1024 &&
        MaxProgramMilliseconds is >= 1 and <= 2000 && StartupMilliseconds is >= 1 and <= 5000 &&
        JobMilliseconds is >= 1 and <= 30_000;

    internal bool ValidHostConfiguration => ValidLimits && InstallationId != Guid.Empty &&
        Path.IsPathFullyQualified(WorkspaceRoot) && WorkspaceRoot.IndexOfAny([',', '"', '\r', '\n']) < 0 &&
        IsImageId(PythonImageId) &&
        ((CompileImageId.Length == 0 && NativeRuntimeImageId.Length == 0) ||
         (IsImageId(CompileImageId) && IsImageId(NativeRuntimeImageId) && CompileImageId != NativeRuntimeImageId &&
          System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
              System.Runtime.InteropServices.Architecture.X64));

    private static bool IsImageId(string id) =>
        Regex.IsMatch(id, "\\Asha256:[a-f0-9]{64}\\z", RegexOptions.CultureInvariant);
}
