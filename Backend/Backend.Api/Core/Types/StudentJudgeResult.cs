using Backend.Persistence.Judge;
using Backend.Persistence.Entities.Judge;
using Sqids;

namespace Backend.Api.Core.Types;

internal static class StudentJudgeResult
{
    internal static string Status(SubmissionStatus status) => status switch
    {
        SubmissionStatus.Queued => "Queued",
        SubmissionStatus.Running => "Running",
        SubmissionStatus.Accepted => "Accepted",
        SubmissionStatus.CompilationError => "CompilationError",
        SubmissionStatus.WrongAnswer or SubmissionStatus.RuntimeError or SubmissionStatus.TimeLimitExceeded => "Failed",
        _ => "SystemError"
    };

    internal static string? Diagnostic(SubmissionStatus status, string? compileError = null) => status switch
    {
        SubmissionStatus.CompilationError => JudgeStudentDiagnostics.Sanitize(compileError) is { } feedback &&
            !string.IsNullOrWhiteSpace(feedback) ? feedback : "The program could not be compiled.",
        SubmissionStatus.SystemError => "The judge could not complete the submission.",
        _ => null
    };

    internal static string Outcome(bool? passed) => passed switch
    {
        true => "Passed",
        false => "Failed",
        null => "Unevaluated"
    };

    internal static VisibleProblemTestResultResponse VisibleCase(SqidsEncoder<long> sqids, long testCaseId,
        bool? passed, string? stdout, string? runtimeDiagnostic) =>
        new(sqids.Encode(testCaseId), Outcome(passed), JudgeStudentDiagnostics.Sanitize(stdout), JudgeStudentDiagnostics.Sanitize(runtimeDiagnostic));
}
