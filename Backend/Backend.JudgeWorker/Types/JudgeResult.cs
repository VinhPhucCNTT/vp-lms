using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;

namespace Backend.JudgeWorker.Types;

public sealed record JudgeResult(SubmissionStatus Status, IReadOnlyList<JudgeCaseOutcome> Outcomes,
    string? CompileDiagnostic = null);

internal enum PythonCaseStatus { Exited, TimedOut, OutputLimit, InfrastructureError }

internal sealed record PythonCaseResult(PythonCaseStatus Status, int ExitCode = 0, string? Stdout = null,
    bool CleanupUnconfirmed = false);

internal sealed class JudgeInfrastructureException : Exception
{
    public JudgeInfrastructureException(string safeReason) : base(safeReason) { }
}

internal sealed class JudgeCompilationException(string diagnostic) : Exception("The compilation failed.")
{
    internal string Diagnostic { get; } = diagnostic;
}
