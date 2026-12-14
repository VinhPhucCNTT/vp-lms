using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Api.Core.Common;

namespace Backend.Api.Core.Types;

public sealed record AssessmentQuestionWriteRequest(string? Type, string? Prompt, JsonElement Points, JsonElement Content,
    string? GroupId = null);

public sealed record AssessmentQuestionReorderRequest(string? QuestionId, string? NeighborId);

public sealed record AssessmentQuestionCopyRequest(string? BankId, string?[]? QuestionIds, JsonElement Points, string? GroupId);

public sealed record AssessmentQuestionCopyResponse(string Revision, IReadOnlyList<string> QuestionIds);

public sealed record AssessmentGroupWriteRequest(int? DrawCount, JsonElement PointsPerQuestion);

public sealed record AssessmentGroupReorderRequest(string? GroupId, string? NeighborId);

public sealed record AssessmentGroupMembershipRequest(string?[]? QuestionIds, [property: JsonRequired] string? GroupId);

public sealed record AssessmentGroupMutationResponse(string Revision, string? GroupId);

public sealed record ManagedAssessmentQuestion(string Id, string Type, string Prompt, decimal Points, int OrderIndex,
    string? GroupId, bool BankLinked, JsonElement? Content, string? ContentIssue);

public sealed record ManagedAssessmentQuestionGroup(string Id, int OrderIndex, int CandidateCount, int DrawCount,
    decimal PointsPerQuestion, bool IsDeleted);

public sealed record AssessmentQuestionManagementResponse(ManagedAssessmentResponse Settings,
    IReadOnlyList<ManagedAssessmentQuestion> Questions, IReadOnlyList<ManagedAssessmentQuestionGroup> Groups,
    IReadOnlyList<string> ReadOnlyReasons, int LiveQuestionCount, int? ParticipationQuestionCount,
    decimal? AvailablePoints, string? SelectionIssue, Error? PublicationIssue = null, bool IsGrouped = false);

public sealed record AssessmentQuestionMutationResponse(string Revision, string QuestionId);
