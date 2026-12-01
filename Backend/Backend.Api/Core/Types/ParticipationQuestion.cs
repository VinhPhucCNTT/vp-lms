using System.Text.Json;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Core.Types;

public sealed class ParticipationQuestion
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private ParticipationQuestion(QuestionType type, IReadOnlyList<QuestionOption>? options = null,
        ShortAnswerQuestion? shortAnswer = null, bool? correctBoolean = null)
    {
        Type = type;
        Options = options ?? [];
        ShortAnswer = shortAnswer;
        CorrectBoolean = correctBoolean;
    }

    private QuestionType Type { get; }
    internal IReadOnlyList<QuestionOption> Options { get; }
    internal ShortAnswerQuestion? ShortAnswer { get; }
    internal bool? CorrectBoolean { get; }

    public static ParticipationQuestion? Read(QuestionType type, JsonDocument data)
    {
        var root = data.RootElement;
        if (type == QuestionType.TrueFalse)
            return ReadSingleProperty(data) is { } key && NameMatches(key, "correctAnswer") &&
                ReadBoolean(key.Value) is { } correctBoolean
                ? new ParticipationQuestion(type, correctBoolean: correctBoolean) : null;

        if (type is QuestionType.MultipleChoice or QuestionType.MultipleSelect)
        {
            if (!TryProperty(root, "options", out var rawOptions) ||
                rawOptions.ValueKind != JsonValueKind.Array || rawOptions.GetArrayLength() < 2)
                return null;

            var options = new List<QuestionOption>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in rawOptions.EnumerateArray())
            {
                if (!TryProperty(raw, "id", out var rawId) || ReadString(rawId) is not { } id ||
                    string.IsNullOrWhiteSpace(id) || !ids.Add(id) ||
                    !TryProperty(raw, "text", out var rawText) || ReadString(rawText) is not { } text ||
                    string.IsNullOrWhiteSpace(text) || !TryProperty(raw, "isCorrect", out var correct) ||
                    correct.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False))
                    return null;
                options.Add(new QuestionOption { Id = id, Text = text, IsCorrect = correct.ValueKind == JsonValueKind.True });
            }
            var correctCount = options.Count(o => o.IsCorrect);
            return correctCount == 0 || (type == QuestionType.MultipleChoice && correctCount != 1)
                ? null : new ParticipationQuestion(type, options);
        }

        if (type != QuestionType.ShortAnswer ||
            !TryProperty(root, "acceptedAnswers", out var accepted) ||
            accepted.ValueKind != JsonValueKind.Array || accepted.GetArrayLength() == 0 ||
            !TryProperty(root, "isCaseSensitive", out var caseSensitive) ||
            caseSensitive.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False))
            return null;

        var answers = new List<string>();
        foreach (var value in accepted.EnumerateArray())
        {
            var text = ReadString(value);
            if (string.IsNullOrWhiteSpace(text))
                return null;
            answers.Add(text);
        }
        return new ParticipationQuestion(type, shortAnswer: new ShortAnswerQuestion
        {
            AcceptedAnswers = answers,
            IsCaseSensitive = caseSensitive.ValueKind == JsonValueKind.True
        });
    }

    public JsonDocument PublicData() => Type is QuestionType.ShortAnswer or QuestionType.TrueFalse
        ? JsonSerializer.SerializeToDocument(new { })
        : JsonSerializer.SerializeToDocument(new { options = Options.Select(o => new { id = o.Id, text = o.Text }) });

    public AttemptAnswerData? ReadAnswer(JsonDocument? answer)
    {
        if (ReadSingleProperty(answer) is not { } field)
            return null;

        if (Type == QuestionType.TrueFalse && NameMatches(field, "value") && ReadBoolean(field.Value) is { } boolean)
            return new AttemptAnswerData(Value: boolean);

        if (Type == QuestionType.MultipleChoice && NameMatches(field, "selectedOptionId"))
        {
            var id = ReadString(field.Value);
            return Options.Any(o => o.Id == id) ? new AttemptAnswerData(SelectedOptionId: id) : null;
        }

        if (Type == QuestionType.MultipleSelect && NameMatches(field, "selectedOptionIds") &&
            field.Value.ValueKind == JsonValueKind.Array)
        {
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in field.Value.EnumerateArray())
            {
                var id = ReadString(value);
                if (id is null || !selected.Add(id) || !Options.Any(o => o.Id == id))
                    return null;
            }
            return new AttemptAnswerData(SelectedOptionIds: selected.Order(StringComparer.Ordinal).ToArray());
        }

        if (Type == QuestionType.ShortAnswer && NameMatches(field, "text") &&
            ReadString(field.Value) is { } text)
            return new AttemptAnswerData(Text: string.IsNullOrWhiteSpace(text) ? "" : text);

        return null;
    }

    public static JsonDocument WriteAnswer(AttemptAnswerData answer) => JsonSerializer.SerializeToDocument(answer, Json);

    public static bool Equivalent(AttemptAnswerData answer, AttemptAnswerData? saved) =>
        saved is not null && answer.SelectedOptionId == saved.SelectedOptionId && answer.Text == saved.Text &&
        answer.Value == saved.Value &&
        (answer.SelectedOptionIds is null ? saved.SelectedOptionIds is null :
            saved.SelectedOptionIds is not null && answer.SelectedOptionIds.SequenceEqual(saved.SelectedOptionIds));

    private static JsonProperty? ReadSingleProperty(JsonDocument? data)
    {
        if (data?.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var fields = data.RootElement.EnumerateObject();
        if (!fields.MoveNext())
            return null;
        var field = fields.Current;
        return fields.MoveNext() ? null : field;
    }

    private static bool? ReadBoolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    // A missing optional property is undefined. Repeated names, including casing aliases, are ambiguous.
    private static bool TryProperty(JsonElement value, string name, out JsonElement property)
    {
        property = default;
        if (value.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var field in value.EnumerateObject())
        {
            if (!NameMatches(field, name))
                continue;
            if (property.ValueKind != JsonValueKind.Undefined)
                return false;
            property = field.Value;
        }
        return true;
    }

    private static bool NameMatches(JsonProperty field, string name)
    {
        try
        {
            return string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string? ReadString(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            var text = value.GetString();
            return text?.Contains('\0') == true ? null : text;
        }
        catch (InvalidOperationException)
        {
            // Invalid Unicode escape sequences cannot be persisted in PostgreSQL JSONB.
            return null;
        }
    }
}
