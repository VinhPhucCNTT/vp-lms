using System.Text;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;

namespace Backend.Api.Core.Common;

internal static class CodingAuthoring
{
    internal const int TimeLimitMs = 1000;
    internal const int MemoryLimitMb = 128;
    internal const int MaxRequestBytes = 1664 * 1024;
    private static readonly JudgeLifecycleLimits Limits = new();
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal sealed record Settings(string Title, string Statement, string? Constraints, ProblemDifficulty Difficulty);

    internal static ProgrammingLanguage[]? NormalizeLanguages(string?[]? languages)
    {
        if (languages is null)
            return [ProgrammingLanguage.Python];
        if (languages.Length is < 1 or > 3 || languages.Distinct(StringComparer.Ordinal).Count() != languages.Length ||
            languages.Any(language => language is not ("Python" or "C" or "Cpp")))
            return null;
        return languages.Select(language => Enum.Parse<ProgrammingLanguage>(language!)).Order().ToArray();
    }

    internal static Settings? Normalize(CodingDraftRequest request)
    {
        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title) || !ValidText(title, CourseMetadata.MaxTitleLength) ||
            !ValidText(request.Statement, LessonText.MaxMarkdownLength) ||
            (request.Constraints is not null && !ValidText(request.Constraints, LessonText.MaxMarkdownLength)) ||
            !Enum.GetNames<ProblemDifficulty>().Contains(request.Difficulty, StringComparer.Ordinal))
            return null;

        return new(title, request.Statement!, request.Constraints, Enum.Parse<ProblemDifficulty>(request.Difficulty!));
    }

    internal static bool ValidCaseText(string? value) => ValidText(value, Limits.MaxCaseBytes, Limits.MaxCaseBytes);
    internal static bool ValidCount(int count) => count <= Limits.MaxTestCases;

    internal static string? PublicationIssue(CodingProblem problem, IReadOnlyList<ProblemTestCase> cases, int profileCount)
    {
        if (string.IsNullOrWhiteSpace(problem.ProblemStatementMarkdown))
            return "Enter a problem statement before publishing.";
        if (profileCount == 0 || problem.TimeLimitMs is < 1 or > TimeLimitMs ||
            problem.MemoryLimitMb is < 1 or > MemoryLimitMb)
            return "Publication requires a valid set of approved languages and supported execution limits.";
        if (!ValidCount(cases.Count) || cases.Any(test => !ValidCaseText(test.Input) || !ValidCaseText(test.ExpectedOutput)))
            return "The saved test cases exceed the supported limits.";
        if (!cases.Any(test => test.IsVisible) || !cases.Any(test => !test.IsVisible))
            return "Add at least one visible example and one hidden test case.";
        return null;
    }

    private static bool ValidText(string? value, int maxLength, int maxBytes = int.MaxValue)
    {
        if (value is null || value.Length > maxLength || value.Contains('\0'))
            return false;
        try { return Utf8.GetByteCount(value) <= maxBytes; }
        catch (EncoderFallbackException) { return false; }
    }
}
