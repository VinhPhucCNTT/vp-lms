using System.Text.Json.Serialization;

namespace Backend.Api.Core.Types;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record AssignmentCreateRequest(
    Guid? CreationOperationId, string? Title, string? ContentMarkdown, string? SubmissionType,
    string?[]? AllowedExtensions, int? MaxFileSizeKb, int? MaxFileCount, int? MinTextLength, int? MaxTextLength,
    string? OpenDate, string? CloseDate);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record AssignmentEditRequest(string? Title, string? ContentMarkdown);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record AssignmentPublicationRequest(bool? IsPublished);

public record ManagedAssignmentResponse(
    string Id, string ModuleId, string Title, int OrderIndex, bool IsPublished, string ContentMarkdown,
    Guid? CreationOperationId, string SubmissionType, string[]? AllowedExtensions, int? MaxFileSizeKb,
    int? MaxFileCount, int? MinTextLength, int? MaxTextLength, DateTime? OpenDate, DateTime? CloseDate);

public record AssignmentCreationRecoveryResponse(ManagedAssignmentResponse? Assignment);
