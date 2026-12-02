using System.Text.Json.Serialization;

namespace Backend.Judge.Contracts;

public sealed record JudgeSubmissionMessage(long SubmissionId, Guid DispatchToken)
{
    [JsonIgnore]
    public bool HasValidIdentity => SubmissionId > 0 && DispatchToken != Guid.Empty;
}
