using System.Text.Json;
using System.Text.Json.Serialization;

namespace Backend.Api.Core.Types;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class AssessmentSettingsRequest
{
    // Undefined means unchanged on edit. Only description and dates can be cleared with null.
    public JsonElement Title { get; init; }
    public JsonElement Description { get; init; }
    public JsonElement TimeLimitMinutes { get; init; }
    public JsonElement MaxAttempts { get; init; }
    public JsonElement AvailableFrom { get; init; }
    public JsonElement AvailableUntil { get; init; }
    public JsonElement ShowResults { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class AssessmentCreateRequest : AssessmentSettingsRequest
{
    public Guid? CreationOperationId { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class AssessmentSettingsUpdateRequest : AssessmentSettingsRequest
{
    public string? ExpectedRevision { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssessmentPublicationRequest(bool? IsPublished, string? ExpectedRevision);

public sealed record ManagedAssessmentResponse(string Id, string ModuleId, string Title, string Description,
    int OrderIndex, bool IsPublished, Guid? CreationOperationId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)] double TimeLimitMinutes, int MaxAttempts,
    DateTime? AvailableFrom, DateTime? AvailableUntil, bool ShowResults, bool PasswordRequired, string Revision);

public sealed record AssessmentCreationRecoveryResponse(ManagedAssessmentResponse? Assessment);
