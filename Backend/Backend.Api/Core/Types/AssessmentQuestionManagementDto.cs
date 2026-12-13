using System.Text.Json;
using Backend.Api.Core.Common;

namespace Backend.Api.Core.Types;

public sealed record AssessmentQuestionWriteRequest(string? Type, string? Prompt, JsonElement Points, JsonElement Content);

public sealed record AssessmentQuestionReorderRequest(string? QuestionId, string? NeighborId);

public sealed record ManagedAssessmentQuestion(string Id, string Type, string Prompt, decimal Points, int OrderIndex,
    string? GroupId, bool BankLinked, JsonElement? Content, string? ContentIssue);

public sealed record ManagedAssessmentQuestionGroup(string Id, int OrderIndex, int CandidateCount, int DrawCount,
    decimal PointsPerQuestion, bool IsDeleted);

public sealed record AssessmentQuestionManagementResponse(ManagedAssessmentResponse Settings,
    IReadOnlyList<ManagedAssessmentQuestion> Questions, IReadOnlyList<ManagedAssessmentQuestionGroup> Groups,
    IReadOnlyList<string> ReadOnlyReasons, int LiveQuestionCount, int? ParticipationQuestionCount,
    decimal? AvailablePoints, string? SelectionIssue, Error? PublicationIssue = null);

public sealed record AssessmentQuestionMutationResponse(string Revision, string QuestionId);
