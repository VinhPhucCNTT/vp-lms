using System.Text.Json;
using Backend.Judge.Contracts;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;

namespace Backend.Api.Tests.Core;

public sealed class JudgeLifecycleTests
{
    [Fact]
    public void DispatchRequiresBothTheInternalIdAndAnOpaqueToken()
    {
        var expected = new JudgeSubmissionMessage(9, Guid.NewGuid());
        var json = JsonSerializer.Serialize(expected);
        Assert.Equal(expected, JsonSerializer.Deserialize<JudgeSubmissionMessage>(json));
        Assert.DoesNotContain("HasValidIdentity", json);
        Assert.False(JsonSerializer.Deserialize<JudgeSubmissionMessage>("""{"SubmissionId":9}""")!.HasValidIdentity);
        Assert.False((expected with { SubmissionId = 0 }).HasValidIdentity);
        Assert.False((expected with { DispatchToken = Guid.Empty }).HasValidIdentity);
    }

    [Fact]
    public void VerdictRequiresACompleteCaseSetExceptOnInfrastructureFailure()
    {
        JudgeCaseOutcome[] passed = [new(1, true), new(2, true)];
        JudgeCaseOutcome[] mixed = [new(1, true), new(2, false)];
        Assert.True(JudgeVerdict.IsConsistent(SubmissionStatus.Accepted, 2, passed));
        Assert.False(JudgeVerdict.IsConsistent(SubmissionStatus.Accepted, 2, mixed));
        Assert.False(JudgeVerdict.IsConsistent(SubmissionStatus.Accepted, 2, passed[..1]));
        Assert.False(JudgeVerdict.IsConsistent(SubmissionStatus.Accepted, 2, [passed[0], passed[0]]));
        Assert.False(JudgeVerdict.IsConsistent(SubmissionStatus.Accepted, 0, []));
        Assert.True(JudgeVerdict.IsConsistent(SubmissionStatus.RuntimeError, 2, mixed));
        Assert.False(JudgeVerdict.IsConsistent(SubmissionStatus.RuntimeError, 2, mixed[1..]));
        Assert.False(JudgeVerdict.IsConsistent(SubmissionStatus.Running, 2, mixed));
        Assert.True(JudgeVerdict.IsConsistent(SubmissionStatus.SystemError, 2, mixed[1..]));
    }
}
