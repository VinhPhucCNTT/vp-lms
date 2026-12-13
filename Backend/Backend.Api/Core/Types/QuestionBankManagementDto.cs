using System.Text.Json;

namespace Backend.Api.Core.Types;

internal sealed record CreateQuestionBankRequest(string? CourseId, string? Name, string? Description);
internal sealed record EditQuestionBankRequest(string? Name, string? Description);
internal sealed record WriteBankQuestionRequest(string? Type, string? Prompt, JsonElement Content);

internal sealed record ManagedQuestionBank(string Id, string CourseId, string? CourseTitle, string Name,
    string? Description, int QuestionCount);
internal sealed record ManagedBankQuestion(string Id, string BankId, string Type, string Prompt,
    JsonElement? Content, string? ContentIssue);
