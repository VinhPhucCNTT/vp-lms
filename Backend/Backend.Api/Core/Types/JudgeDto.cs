using System.Text.Json.Serialization;

namespace Backend.Api.Core.Types;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProblemSubmissionRequest(string? ProfileId, string? SourceCode);

public sealed record CompilerProfileResponse(string Id, string Name, string Language);

public sealed record ProblemSubmissionResponse(
    string Id, string ActivityId, string SourceCode, CompilerProfileResponse? CompilerProfile,
    string Status, string? Diagnostic, IReadOnlyList<VisibleProblemTestResultResponse> VisibleResults,
    IReadOnlyList<HiddenProblemTestResultResponse> HiddenResults);

public sealed record VisibleProblemTestResultResponse(string TestCaseId, string Outcome, string? Stdout, string? RuntimeDiagnostic);
public sealed record HiddenProblemTestResultResponse(string Outcome);
