using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Api.Core.Common;
using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Services.Assessments;

internal sealed record AuthoredQuestion(QuestionType Type, string Prompt, decimal Points, JsonDocument Content);

internal static class AssessmentQuestionAuthoring
{
    internal const int MaxQuestions = 100;
    internal const int MaxRequestBytes = 128 * 1024;

    internal static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict
    };

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Error InvalidContent = new("assessment_question.invalid_content", "Supply valid grading content for the question type.");

    internal static Result<AuthoredQuestion> Validate(AssessmentQuestionWriteRequest request, AssessmentQuestion? existing)
    {
        var type = request.Type switch
        {
            nameof(QuestionType.MultipleChoice) => QuestionType.MultipleChoice,
            nameof(QuestionType.MultipleSelect) => QuestionType.MultipleSelect,
            nameof(QuestionType.ShortAnswer) => QuestionType.ShortAnswer,
            nameof(QuestionType.TrueFalse) => QuestionType.TrueFalse,
            _ => (QuestionType?)null
        };
        if (type is null)
            return Result.Failure<AuthoredQuestion>("assessment_question.invalid_type", "Choose a supported question type.");
        if (CleanText(request.Prompt, 4000) is not { } prompt)
            return Result.Failure<AuthoredQuestion>("assessment_question.invalid_prompt", "Enter a prompt of up to 4,000 characters.");
        if (ReadPoints(request.Points) is not { } points)
            return Result.Failure<AuthoredQuestion>("assessment_question.invalid_points", "Enter points from 0.01 to 999.99 with up to two decimal places.");
        if (request.Content.ValueKind != JsonValueKind.Object)
            return Result.Failure<AuthoredQuestion>(InvalidContent);

        JsonDocument? content;
        try
        {
            content = type switch
            {
                QuestionType.MultipleChoice or QuestionType.MultipleSelect => ReadChoices(request.Content,
                    existing?.QuestionType == type ? ParticipationQuestion.Read(type.Value, existing.QuestionData) : null),
                QuestionType.ShortAnswer => ReadShortText(request.Content),
                QuestionType.TrueFalse => request.Content.Deserialize<BooleanInput>(RequestJson)?.CorrectAnswer is { } key
                    ? JsonSerializer.SerializeToDocument(new { correctAnswer = key }) : null,
                _ => null
            };
        }
        catch (JsonException)
        {
            return Result.Failure<AuthoredQuestion>(InvalidContent);
        }
        catch (InvalidOperationException)
        {
            // Invalid Unicode escapes can fail when a JsonElement is read as a string.
            return Result.Failure<AuthoredQuestion>(InvalidContent);
        }

        if (content is not null && ParticipationQuestion.Read(type.Value, content) is not null)
            return Result.Success(new AuthoredQuestion(type.Value, prompt, points, content));
        content?.Dispose();
        return Result.Failure<AuthoredQuestion>(InvalidContent);
    }

    internal static JsonElement? OwnerContent(AssessmentQuestion question)
    {
        var content = ParticipationQuestion.Read(question.QuestionType, question.QuestionData);
        if (content is null)
            return null;
        if (content.CorrectBoolean is { } key)
            return JsonSerializer.SerializeToElement(new { correctAnswer = key });
        if (content.ShortAnswer is { } text)
            return JsonSerializer.SerializeToElement(text, RequestJson);
        return JsonSerializer.SerializeToElement(new { options = content.Options }, RequestJson);
    }

    private static decimal? ReadPoints(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number)
            return null;
        var raw = value.GetRawText();
        var dot = raw.IndexOf('.');
        if (raw.Length > 6 || (dot >= 0 && raw.Length - dot > 3) ||
            !decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var points))
            return null;
        return points is >= 0.01m and <= 999.99m ? points : null;
    }

    private static string? CleanText(string? text, int max)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > max || text.Contains('\0'))
            return null;
        try
        {
            StrictUtf8.GetByteCount(text);
            return text;
        }
        catch (EncoderFallbackException)
        {
            return null;
        }
    }

    private static JsonDocument? ReadChoices(JsonElement content, ParticipationQuestion? existing)
    {
        if (content.Deserialize<ChoiceInput>(RequestJson)?.Options is not { Length: >= 2 and <= 12 } options)
            return null;

        var available = existing?.Options.Select(option => option.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        var used = new HashSet<string>(StringComparer.Ordinal);
        var stored = new List<QuestionOption>(options.Length);
        foreach (var option in options)
        {
            if (CleanText(option?.Text, 500) is not { } text || option?.IsCorrect is not { } isCorrect)
                return null;

            string id;
            if (option.Id.ValueKind == JsonValueKind.Undefined)
            {
                do { id = Guid.NewGuid().ToString("D"); } while (available.Contains(id) || used.Contains(id));
            }
            else if (option.Id.ValueKind == JsonValueKind.String && option.Id.GetString() is { } supplied &&
                available.Contains(supplied))
            {
                id = supplied;
            }
            else
            {
                return null;
            }

            if (!used.Add(id))
                return null;
            stored.Add(new QuestionOption { Id = id, Text = text, IsCorrect = isCorrect });
        }
        return JsonSerializer.SerializeToDocument(new { options = stored }, RequestJson);
    }

    private static JsonDocument? ReadShortText(JsonElement content)
    {
        var input = content.Deserialize<ShortTextInput>(RequestJson);
        if (input?.AcceptedAnswers is not { Length: >= 1 and <= 20 } answers || input.IsCaseSensitive is not { } sensitive)
            return null;

        var stored = new List<string>(answers.Length);
        foreach (var answer in answers)
        {
            // The student answer control is a single-line input.
            if (CleanText(answer, 500) is not { } text || text.Contains('\r') || text.Contains('\n'))
                return null;
            stored.Add(text);
        }
        return JsonSerializer.SerializeToDocument(new { acceptedAnswers = stored, isCaseSensitive = sensitive });
    }

    private sealed record ChoiceInput(OptionInput?[]? Options);
    private sealed record OptionInput(JsonElement Id, string? Text, bool? IsCorrect);
    private sealed record ShortTextInput(string?[]? AcceptedAnswers, bool? IsCaseSensitive);
    private sealed record BooleanInput(bool? CorrectAnswer);
}
