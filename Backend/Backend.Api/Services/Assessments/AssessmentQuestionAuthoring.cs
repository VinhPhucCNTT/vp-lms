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
        var header = ValidateHeader(request.Type, request.Prompt);
        if (!header.IsSuccess)
            return Result.Failure<AuthoredQuestion>(header.Error!);
        if (ReadPoints(request.Points) is not { } points)
            return Result.Failure<AuthoredQuestion>("assessment_question.invalid_points", "Enter points from 0.01 to 999.99 with up to two decimal places.");
        var (type, prompt) = header.Value;
        var content = ValidateContent(type, request.Content, existing?.QuestionType, existing?.QuestionData);
        return content.Value is { } saved
            ? Result.Success(new AuthoredQuestion(type, prompt, points, saved))
            : Result.Failure<AuthoredQuestion>(content.Error!);
    }

    internal static Result<(QuestionType Type, string Prompt)> ValidateHeader(string? questionType, string? text)
    {
        var type = questionType switch
        {
            nameof(QuestionType.MultipleChoice) => QuestionType.MultipleChoice,
            nameof(QuestionType.MultipleSelect) => QuestionType.MultipleSelect,
            nameof(QuestionType.ShortAnswer) => QuestionType.ShortAnswer,
            nameof(QuestionType.TrueFalse) => QuestionType.TrueFalse,
            _ => (QuestionType?)null
        };
        if (type is null)
            return Result.Failure<(QuestionType, string)>("assessment_question.invalid_type", "Choose a supported question type.");
        if (CleanText(text, 4000) is not { } prompt)
            return Result.Failure<(QuestionType, string)>("assessment_question.invalid_prompt", "Enter a prompt of up to 4,000 characters.");
        return Result.Success((type.Value, prompt));
    }

    internal static Result<JsonDocument> ValidateContent(QuestionType type, JsonElement input,
        QuestionType? existingType, JsonDocument? existingData)
    {
        if (input.ValueKind != JsonValueKind.Object)
            return Result.Failure<JsonDocument>(InvalidContent);

        JsonDocument? content;
        try
        {
            content = type switch
            {
                QuestionType.MultipleChoice or QuestionType.MultipleSelect => ReadChoices(input,
                    existingType == type && existingData is not null ? ParticipationQuestion.Read(type, existingData) : null),
                QuestionType.ShortAnswer => ReadShortText(input),
                QuestionType.TrueFalse => input.Deserialize<BooleanInput>(RequestJson)?.CorrectAnswer is { } key
                    ? JsonSerializer.SerializeToDocument(new { correctAnswer = key }) : null,
                _ => null
            };
        }
        catch (JsonException)
        {
            return Result.Failure<JsonDocument>(InvalidContent);
        }
        catch (InvalidOperationException)
        {
            // Invalid Unicode escapes can fail when a JsonElement is read as a string.
            return Result.Failure<JsonDocument>(InvalidContent);
        }

        if (content is not null && ParticipationQuestion.Read(type, content) is not null)
            return Result.Success(content);
        content?.Dispose();
        return Result.Failure<JsonDocument>(InvalidContent);
    }

    internal static JsonElement? OwnerContent(AssessmentQuestion question) =>
        OwnerContent(question.QuestionType, question.QuestionData);

    internal static AssessmentQuestion? CopySnapshot(Question source, long assessmentId, long? groupId, decimal points, int order)
    {
        if (!ValidateHeader(source.QuestionType.ToString(), source.Text).IsSuccess ||
            OwnerContent(source.QuestionType, source.QuestionData) is not { } ownerContent)
            return null;

        // Validate using the existing choice IDs, then persist the source document verbatim.
        var validated = ValidateContent(source.QuestionType, ownerContent, source.QuestionType, source.QuestionData);
        if (validated.Value is not { } accepted)
            return null;
        using (accepted)
        {
            return new AssessmentQuestion
            {
                AssessmentId = assessmentId,
                GroupId = groupId,
                QuestionId = source.Id,
                Text = source.Text,
                QuestionType = source.QuestionType,
                QuestionData = JsonDocument.Parse(source.QuestionData.RootElement.GetRawText()),
                OrderIndex = order,
                Points = points
            };
        }
    }

    internal static JsonElement? OwnerContent(QuestionType type, JsonDocument data)
    {
        var content = ParticipationQuestion.Read(type, data);
        if (content is null)
            return null;
        if (content.CorrectBoolean is { } key)
            return JsonSerializer.SerializeToElement(new { correctAnswer = key });
        if (content.ShortAnswer is { } text)
            return JsonSerializer.SerializeToElement(text, RequestJson);
        return JsonSerializer.SerializeToElement(new { options = content.Options }, RequestJson);
    }

    internal static decimal? ReadPoints(JsonElement value)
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

    internal static string? CleanText(string? text, int max)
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
