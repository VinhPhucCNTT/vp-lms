using Backend.Api.Core.Common;
using Backend.Persistence.Judge;

namespace Backend.Api.Core.Types;

internal static class StudentSourceCode
{
    internal static Error? Validate(string? source) => JudgeSource.Validate(source) switch
    {
        JudgeSourceValidation.Valid => null,
        JudgeSourceValidation.Blank => new("judge.invalid_source", "Enter a complete source program."),
        JudgeSourceValidation.TooLarge => new("judge.source_too_large", $"Source code must be at most {JudgeSource.MaxBytes} UTF-8 bytes."),
        _ => new("judge.invalid_source", "Source code must be valid UTF-8 text without null characters.")
    };
}
