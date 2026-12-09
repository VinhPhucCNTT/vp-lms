namespace Backend.Api.Core.Types;

public record ModuleResponse(
    string Id,
    string Title,
    string? Description,
    int OrderIndex
) : IEntityResponse;

public record ModuleCreateRequest(string? Title, string? Description, Guid? CreationOperationId);

public record ModuleMetadataRequest(string? Title, string? Description);

public record ModuleSetResponse(
    string Id,
    string Title,
    string? Description,
    int OrderIndex,
    bool IsPublished
) : IEntityResponse;
