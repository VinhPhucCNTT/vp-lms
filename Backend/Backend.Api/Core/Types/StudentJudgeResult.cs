using System.Globalization;
using System.Text;
using Backend.Persistence.Entities.Judge;
using Sqids;

namespace Backend.Api.Core.Types;

internal static class StudentJudgeResult
{
    internal const int MaxDiagnosticCharacters = 2048;

    internal static string Status(SubmissionStatus status) => status switch
    {
        SubmissionStatus.Queued => "Queued",
        SubmissionStatus.Running => "Running",
        SubmissionStatus.Accepted => "Accepted",
        SubmissionStatus.CompilationError => "CompilationError",
        SubmissionStatus.WrongAnswer or SubmissionStatus.RuntimeError or SubmissionStatus.TimeLimitExceeded => "Failed",
        _ => "SystemError"
    };

    internal static string? Diagnostic(SubmissionStatus status) => status switch
    {
        SubmissionStatus.CompilationError => "The program could not be compiled.",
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
        new(sqids.Encode(testCaseId), Outcome(passed), Sanitize(stdout), Sanitize(runtimeDiagnostic));

    private static string? Sanitize(string? text)
    {
        if (text is null)
            return null;

        var result = new StringBuilder(Math.Min(text.Length, MaxDiagnosticCharacters));
        foreach (var rune in text.AsSpan(0, Math.Min(text.Length, MaxDiagnosticCharacters)).EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (rune.Value is '\n' or '\r' or '\t' || category is not (UnicodeCategory.Control or UnicodeCategory.Format))
                result.Append(rune.ToString());
        }

        return result.ToString();
    }
}
