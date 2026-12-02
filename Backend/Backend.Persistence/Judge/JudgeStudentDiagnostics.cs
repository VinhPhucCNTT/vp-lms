using System.Globalization;
using System.Text;

namespace Backend.Persistence.Judge;

public static class JudgeStudentDiagnostics
{
    private const int MaxCharacters = 2048;

    public static string? Sanitize(string? text)
    {
        if (text is null)
            return null;

        var length = Math.Min(text.Length, MaxCharacters);
        var result = new StringBuilder(length);
        foreach (var rune in text.AsSpan(0, length).EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (rune.Value is '\n' or '\r' or '\t' || category is not (UnicodeCategory.Control or UnicodeCategory.Format))
                result.Append(rune.ToString());
        }

        return result.ToString();
    }
}
