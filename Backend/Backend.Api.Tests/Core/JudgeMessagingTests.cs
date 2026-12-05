using Backend.Api.Services.Judge;
using Backend.Persistence.Judge;
using RabbitMQ.AMQP.Client;
using System.Text.Json;
using Backend.Judge.Contracts;
using Backend.JudgeWorker.Services;
using RabbitMQ.AMQP.Client.Impl;

namespace Backend.Api.Tests.Core;

public class JudgeMessagingTests
{
    [Fact]
    public async Task PreTransferTimeoutPreventsLateSend()
    {
        var transfer = new JudgeTransfer();
        transfer.LostConfirmation();
        Assert.False(transfer.TryStart());
        Assert.Equal(JudgePublicationOutcome.Failed, await transfer.Completion);
    }

    [Fact]
    public async Task TimeoutAfterSendPreservesAmbiguityEvenIfConfirmationArrivesLate()
    {
        var transfer = new JudgeTransfer();
        Assert.True(transfer.TryStart());
        transfer.LostConfirmation();
        transfer.Confirm(OutcomeState.Accepted);
        Assert.Equal(JudgePublicationOutcome.Ambiguous, await transfer.Completion);
    }

    [Theory]
    [InlineData(OutcomeState.Accepted, JudgePublicationOutcome.Confirmed)]
    [InlineData(OutcomeState.Rejected, JudgePublicationOutcome.Failed)]
    [InlineData(OutcomeState.Released, JudgePublicationOutcome.Failed)]
    public async Task BrokerDispositionWinsBeforeDeadline(OutcomeState disposition, JudgePublicationOutcome expected)
    {
        var transfer = new JudgeTransfer();
        Assert.True(transfer.TryStart());
        transfer.Confirm(disposition);
        transfer.LostConfirmation();
        Assert.Equal(expected, await transfer.Completion);
    }

    [Theory]
    [InlineData("amqp://vp8_api:example@localhost/")]
    [InlineData("amqp://guest:example@localhost/vp_lms_8a2")]
    [InlineData("amqp://vp8_api@localhost/vp_lms_8a2")]
    public void EnablementRejectsInvalidTargets(string address) =>
        Assert.Throws<InvalidOperationException>(() => JudgeBrokerTarget.Validate(address, JudgeBrokerTarget.Queue,
            JudgeBrokerTarget.Database, "vp8_owner", worker: false));

    [Fact]
    public void SettingsSelectDedicatedVhostAndDecodeCredentials()
    {
        var settings = JudgeBrokerTarget.Validate("amqp://vp8_worker:example%2Fonly@localhost:5672/vp_lms_8a2",
            JudgeBrokerTarget.Queue, JudgeBrokerTarget.Database, "vp8_worker", true).Settings();
        Assert.Equal("vp_lms_8a2", settings.VirtualHost);
        Assert.Equal("example/only", settings.Password);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("invalid")]
    [InlineData("{\"SubmissionId\":2}")]
    public async Task MalformedDeliveryNeverClaims(string body)
    {
        var result = await RabbitMqConsumer.DecideAsync(new AmqpMessage(System.Text.Encoding.UTF8.GetBytes(body)),
            new Processor(() => throw new InvalidOperationException()), CancellationToken.None);
        Assert.Equal(DeliveryDecision.Discard, result);
    }

    [Theory]
    [InlineData(ProcessingResult.Finalized, "Accept")]
    [InlineData(ProcessingResult.Obsolete, "Discard")]
    [InlineData(ProcessingResult.Interrupted, "Discard")]
    public async Task SettlementFollowsFencedResult(ProcessingResult state, string decision) =>
        Assert.Equal(decision, (await RabbitMqConsumer.DecideAsync(Delivery(), new Processor(() => state), default)).ToString());

    [Fact]
    public async Task RetryPreclaimTransportFailureAndLeaveShutdownUnsettled()
    {
        Assert.Equal(DeliveryDecision.Retry, await RabbitMqConsumer.DecideAsync(Delivery(),
            new Processor(() => throw new IOException()), default));
        Assert.Equal(DeliveryDecision.Unsettled, await RabbitMqConsumer.DecideAsync(Delivery(),
            new Processor(() => throw new OperationCanceledException()), new CancellationToken(true)));
    }

    private static AmqpMessage Delivery() => new(JsonSerializer.SerializeToUtf8Bytes(new JudgeSubmissionMessage(3, Guid.NewGuid())));

    private sealed class Processor(Func<ProcessingResult> process) : ISubmissionProcessor
    {
        public Task<ProcessingResult> ProcessAsync(JudgeSubmissionMessage delivery, CancellationToken ct) => Task.FromResult(process());
    }
}
