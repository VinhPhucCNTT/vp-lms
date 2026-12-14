using System.Text.Json.Serialization;

namespace Backend.Api.Core.Types;

public record LessonInfo(
    string ContentMarkdown,
    IReadOnlyList<LessonAttachmentResponse> Attachments
);

public sealed record LessonAttachmentResponse(string Id, string OriginalFileName, long SizeInBytes);

public sealed record LessonAttachmentRecoveryResponse(string State, LessonAttachmentResponse? Attachment = null);

public record LessonResponse(
    ActivityDetailResponse ActivityInfo,
    LessonInfo Info
);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record LessonCreateRequest(string? Title, string? ContentMarkdown, Guid? CreationOperationId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record LessonEditRequest(string? Title, string? ContentMarkdown);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record LessonPublicationRequest(bool? IsPublished);

public record ManagedLessonResponse(string Id, string ModuleId, string Title, int OrderIndex, bool IsPublished,
    string ContentMarkdown, Guid? CreationOperationId);

public record LessonCreationRecoveryResponse(ManagedLessonResponse? Lesson);
