using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Persistence.Entities.Assessments;

namespace Backend.Api.Core.Types;

public record AssessmentInfo(
    string? Description,
    int? TimeLimitMinutes,
    int MaxAttempts,
    DateTime? AvailableFrom,
    DateTime? AvailableUntil,
    bool ShowResults
);

public record AssessmentRequest(
    ActivityRequestInfo ActivityInfo,
    AssessmentInfo Info
);

public record AssessmentResponse(
    ActivityDetailResponse ActivityInfo,
    AssessmentInfo Info,
    int AttemptsUsed = 0,
    string? LatestAttemptStatus = null,
    string? LatestAttemptSqid = null,
    string? ParticipationUnavailableReason = null,
    bool PasswordRequired = false,
    string? LatestCompletedAttemptSqid = null,
    int QuestionCount = 0,
    decimal? AvailablePoints = null
);

public record AssessmentListResponse(
    ActivityResponse ActivityInfo,
    AssessmentInfo Info,
    int QuestionCount,
    int AttemptsUsed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? BestScore,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? BestMaxScore,
    string? LatestAttemptStatus,
    string? LatestAttemptSqid,
    string? ParticipationUnavailableReason,
    bool PasswordRequired,
    string? LatestCompletedAttemptSqid,
    decimal? AvailablePoints = null
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class StartAssessmentRequest
{
    public string? Password { get; init; }
    public string? PreviousAttemptSqid { get; init; }
}

public record AssessmentPasswordStatus(bool PasswordRequired);

public record AssessmentQuestionInfo(
    QuestionType QuestionType,
    string Text,
    JsonDocument QuestionData,
    int OrderIndex,
    decimal Points
);

public record QuestionRequest(
    string QuestionType,
    string Text,
    JsonDocument QuestionData
);

public record QuestionResponse(
    string Id,
    string BankId,
    string QuestionType,
    string Text,
    JsonDocument QuestionData
) : IEntityResponse;

public record AssessmentAttemptResponse(
    string AssessmentAttemptSqid,
    DateTime StartedAt,
    DateTime? SubmittedAt,
    DateTime? ExpiresAt,
    DateTime ServerNow,
    int AttemptNumber,
    string Status
);

public record AssessmentAttemptQuestionResponse(
    string AttemptQuestionSqid,
    string QuestionType,
    string Text,
    JsonDocument QuestionData,
    int OrderIndex,
    decimal Points,
    AttemptAnswerData? AnswerData,
    DateTime? AnsweredAt,
    bool IsFlagged
);

public record AssessmentAttemptDetailResponse(
    string AssessmentAttemptSqid,
    DateTime StartedAt,
    DateTime? SubmittedAt,
    DateTime? ExpiresAt,
    DateTime ServerNow,
    int AttemptNumber,
    string Status,
    IReadOnlyList<AssessmentAttemptQuestionResponse> Questions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AssessmentAggregateResult? Result
);

public record AssessmentAggregateResult(int CorrectCount, int QuestionCount, decimal EarnedPoints,
    decimal AvailablePoints, decimal ScoreOutOfTen)
{
    public static AssessmentAggregateResult From(AssessmentAttempt attempt)
    {
        var available = attempt.Questions.Sum(q => q.Points);
        var earned = attempt.TotalScore ?? 0;
        return new(attempt.Questions.Count(q => q.Answer?.IsCorrect == true), attempt.Questions.Count,
            earned, available, available > 0 ? Math.Round(earned * 10 / available, 2) : 0);
    }
}

public record AttemptAnswerData(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SelectedOptionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? SelectedOptionIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Value = null);

public record SavedAttemptAnswer(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SelectedOptionId,
    DateTime AnsweredAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? SelectedOptionIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Value = null);

public record SaveAttemptAnswerRequest(JsonDocument? AnswerData, DateTime? ExpectedAnsweredAt);
public record SetAttemptQuestionFlagRequest(bool? IsFlagged);
public record AttemptQuestionFlagResponse(bool IsFlagged);

public record QuestionBankInfo(
    string Name,
    string? Description
);
