using System.Text;
using Backend.Api.Core.Common;

namespace Backend.Api.Core.Types;

internal static class StudentSourceCode
{
    internal const int MaxBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static Error? Validate(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return new Error("judge.invalid_source", "Enter a complete source program.");

        if (source.Length > MaxBytes)
            return TooLarge();

        if (source.Contains('\0'))
            return InvalidEncoding();

        try
        {
            return StrictUtf8.GetByteCount(source) <= MaxBytes ? null : TooLarge();
        }
        catch (EncoderFallbackException)
        {
            return InvalidEncoding();
        }
    }

    private static Error TooLarge() => new("judge.source_too_large", $"Source code must be at most {MaxBytes} UTF-8 bytes.");
    private static Error InvalidEncoding() => new("judge.invalid_source", "Source code must be valid UTF-8 text without null characters.");
}
