using System.Text;

namespace Backend.Persistence.Judge;

public enum JudgeSourceValidation { Valid, Blank, InvalidEncoding, TooLarge }

public static class JudgeSource
{
    public const int MaxBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static JudgeSourceValidation Validate(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return JudgeSourceValidation.Blank;
        if (source.Length > MaxBytes)
            return JudgeSourceValidation.TooLarge;
        if (source.Contains('\0'))
            return JudgeSourceValidation.InvalidEncoding;

        try
        {
            return StrictUtf8.GetByteCount(source) <= MaxBytes ? JudgeSourceValidation.Valid : JudgeSourceValidation.TooLarge;
        }
        catch (EncoderFallbackException)
        {
            return JudgeSourceValidation.InvalidEncoding;
        }
    }
}
