using System.Text.Json;
using Backend.Judge.Contracts;
using Backend.Persistence.Judge;
using RabbitMQ.AMQP.Client;
using RabbitMQ.AMQP.Client.Impl;

namespace Backend.Api.Services.Judge;

public interface IJudgePublisher
{
    Task<JudgePublicationOutcome> PublishAsync(JudgeSubmissionMessage message);
}

// Timeout and send compete under the same lock. A timeout winning before send
// forbids a late transfer. After send, only an explicit broker disposition is definitive.
internal sealed class JudgeTransfer
{
    private readonly TaskCompletionSource<JudgePublicationOutcome> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object gate = new();
    private bool started;
    public Task<JudgePublicationOutcome> Completion => completion.Task;

    public bool TryStart()
    {
        lock (gate)
        {
            if (completion.Task.IsCompleted || started)
                return false;
            started = true;
            return true;
        }
    }

    public void LostConfirmation()
    {
        lock (gate)
            completion.TrySetResult(started ? JudgePublicationOutcome.Ambiguous : JudgePublicationOutcome.Failed);
    }

    public void Confirm(OutcomeState state)
    {
        lock (gate)
            completion.TrySetResult(state switch
            {
                OutcomeState.Accepted => JudgePublicationOutcome.Confirmed,
                OutcomeState.Rejected or OutcomeState.Released => JudgePublicationOutcome.Failed,
                _ => JudgePublicationOutcome.Ambiguous
            });
    }
}

internal sealed class JudgePublisher(JudgeBrokerTarget target, ILogger<JudgePublisher> logger) : IJudgePublisher
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(3);

    public async Task<JudgePublicationOutcome> PublishAsync(JudgeSubmissionMessage message)
    {
        var transfer = new JudgeTransfer();
        _ = Task.Run(() => SendAsync(message, transfer));
        try { return await transfer.Completion.WaitAsync(Deadline); }
        catch (TimeoutException)
        {
            transfer.LostConfirmation();
            return await transfer.Completion;
        }
    }

    private async Task SendAsync(JudgeSubmissionMessage message, JudgeTransfer transfer)
    {
        using var deadline = new CancellationTokenSource(Deadline);
        var ct = deadline.Token;
        IEnvironment? environment = null;
        try
        {
            environment = AmqpEnvironment.Create(target.Settings());
            var connection = await environment.CreateConnectionAsync(ct);
            var publisher = await connection.PublisherBuilder().Queue(JudgeBrokerTarget.Queue)
                .PublishTimeout(Deadline).BuildAsync(ct);
            var body = new AmqpMessage(JsonSerializer.SerializeToUtf8Bytes(message)).Durable(true);
            if (transfer.TryStart())
                transfer.Confirm((await publisher.PublishAsync(body, ct)).Outcome.State);
        }
        catch (AmqpMessageRejectedException)
        {
            transfer.Confirm(OutcomeState.Rejected);
        }
        catch (Exception error)
        {
            transfer.LostConfirmation();
            logger.LogWarning("Judge publication interrupted ({FailureType}).", error.GetType().Name);
        }
        finally
        {
            if (environment is not null)
            {
                try { await environment.CloseAsync(); }
                catch (Exception) { logger.LogWarning("Judge publisher cleanup could not be confirmed."); }
            }
        }
    }
}
