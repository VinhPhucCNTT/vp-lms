using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using Backend.Judge.Contracts;
using RabbitMQ.AMQP.Client;
using RabbitMQ.AMQP.Client.Impl;

namespace Backend.JudgeWorker.Services;

internal enum DeliveryDecision { Accept, Discard, Retry, Unsettled }

internal sealed class RabbitMqConsumer(JudgeBrokerTarget target, IServiceScopeFactory scopes,
    DockerRunner runner, IHostApplicationLifetime lifetime, ILogger<RabbitMqConsumer> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private readonly SemaphoreSlim processing = new(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        IEnvironment? environment = null;
        try
        {
            // Acquires the real host lock, reconciles old resources and verifies the pinned image.
            // Opening and closing a workspace here does not execute the supplied text.
            using (var preflight = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
            {
                preflight.CancelAfter(TimeSpan.FromSeconds(15));
                await using var workspace = await runner.OpenAsync("pass", preflight.Token);
            }
            environment = AmqpEnvironment.Create(target.Settings());
            var connection = await environment.CreateConnectionAsync(stoppingToken);
            using var consumer = await connection.ConsumerBuilder().Queue(JudgeBrokerTarget.Queue).InitialCredits(1)
                .MessageHandler(async (context, message) =>
                {
                    await processing.WaitAsync(stoppingToken);
                    try
                    {
                        using var scope = scopes.CreateScope();
                        var processor = scope.ServiceProvider.GetRequiredService<ISubmissionProcessor>();
                        var decision = await DecideAsync(message, processor, stoppingToken);
                        switch (decision)
                        {
                            case DeliveryDecision.Accept: context.Accept(); break;
                            case DeliveryDecision.Discard: context.Discard(); break;
                            case DeliveryDecision.Retry: context.Requeue([], true); break;
                        }
                    }
                    catch (Exception error)
                    {
                        // Do not send a second disposition if settlement itself lost the link.
                        logger.LogError("Judge delivery or settlement interrupted ({FailureType}).", error.GetType().Name);
                        lifetime.StopApplication();
                    }
                    finally
                    {
                        if (runner.IsQuarantined)
                            lifetime.StopApplication();
                        processing.Release();
                    }
                }).BuildAndStartAsync(stoppingToken);
            logger.LogInformation("Judge consumer attached to {Vhost}/{Queue} with one credit.", JudgeBrokerTarget.Vhost, JudgeBrokerTarget.Queue);
            try { await Task.Delay(Timeout.Infinite, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            await processing.WaitAsync();
            processing.Release();
            await consumer.CloseAsync();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError("Judge consumer stopped ({FailureType}).", error.GetType().Name);
            lifetime.StopApplication();
        }
        finally
        {
            if (environment is not null)
            {
                try { await environment.CloseAsync(); }
                catch (Exception) { logger.LogWarning("Judge broker shutdown could not be confirmed."); }
            }
        }
    }

    internal static async Task<DeliveryDecision> DecideAsync(IMessage message, ISubmissionProcessor processor, CancellationToken ct)
    {
        JudgeSubmissionMessage? delivery;
        try
        {
            var body = message.Body();
            if (body is not { Length: > 0 and <= 512 })
                return DeliveryDecision.Discard;
            delivery = JsonSerializer.Deserialize<JudgeSubmissionMessage>(body, Json);
        }
        catch (Exception error) when (error is JsonException or InvalidCastException or InvalidOperationException)
        {
            return DeliveryDecision.Discard;
        }
        if (delivery?.HasValidIdentity != true)
            return DeliveryDecision.Discard;

        try
        {
            return await processor.ProcessAsync(delivery, ct) == ProcessingResult.Finalized
                ? DeliveryDecision.Accept : DeliveryDecision.Discard;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return DeliveryDecision.Unsettled;
        }
        catch (Exception error) when (error is DbException { IsTransient: true } or TimeoutException or IOException)
        {
            return DeliveryDecision.Retry;
        }
    }
}
