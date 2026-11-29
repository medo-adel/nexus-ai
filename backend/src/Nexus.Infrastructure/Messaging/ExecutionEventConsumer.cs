using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Nexus.Infrastructure.Messaging;

/// <summary>
/// RabbitMQ consumer for the .NET API event queues (messaging contracts §2.2):
/// nexus.api.execution-events (execution.*) and nexus.api.approval-events
/// (approval.*), both on nexus.events. Prefetch 10. Ack only after the
/// state change is durably stored; malformed messages are rejected
/// without requeue (dead-lettered). Duplicate eventIds are dropped
/// (in-memory dedup — the contract's Redis dedup key is a Phase 5 item;
/// state writes are idempotent by construction, see ExecutionEventApplier).
/// The broker being down never crashes startup: the loop reconnects with
/// back-off and logs loudly.
/// </summary>
public sealed class ExecutionEventConsumer : BackgroundService
{
    private const string EventsExchange = "nexus.events";
    private const string ExecutionEventsQueue = "nexus.api.execution-events";
    private const string ApprovalEventsQueue = "nexus.api.approval-events";

    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;
    private readonly ILogger<ExecutionEventConsumer> _logger;
    private readonly ConcurrentDictionary<string, DateTime> _seenEventIds = new();

    public ExecutionEventConsumer(
        IServiceProvider services,
        IConfiguration configuration,
        ILogger<ExecutionEventConsumer> logger)
    {
        _services = services;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeLoopAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Execution event consumer disconnected — reconnecting in 10s. " +
                    "Events are durable in RabbitMQ; nothing is lost while the consumer is down.");
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        }
    }

    private async Task ConsumeLoopAsync(CancellationToken ct)
    {
        var factory = new ConnectionFactory
        {
            HostName = _configuration["Nexus:RabbitMqHost"] ?? "localhost",
            UserName = _configuration["NEXUS_RABBITMQ_USERNAME"] ?? "guest",
            Password = _configuration["NEXUS_RABBITMQ_PASSWORD"] ?? "guest",
            AutomaticRecoveryEnabled = true,
        };

        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);

        await channel.ExchangeDeclareAsync(EventsExchange, ExchangeType.Topic,
            durable: true, autoDelete: false, arguments: null, cancellationToken: ct);

        var deadLetterArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = "nexus.dlx",
            ["x-dead-letter-routing-key"] = string.Empty,
        };
        await channel.QueueDeclareAsync(ExecutionEventsQueue, durable: true, exclusive: false,
            autoDelete: false, arguments: deadLetterArgs, cancellationToken: ct);
        await channel.QueueDeclareAsync(ApprovalEventsQueue, durable: true, exclusive: false,
            autoDelete: false, arguments: deadLetterArgs, cancellationToken: ct);
        await channel.QueueBindAsync(ExecutionEventsQueue, EventsExchange, "execution.*", cancellationToken: ct);
        await channel.QueueBindAsync(ExecutionEventsQueue, EventsExchange, "agent.failed", cancellationToken: ct);
        await channel.QueueBindAsync(ApprovalEventsQueue, EventsExchange, "approval.*", cancellationToken: ct);
        await channel.BasicQosAsync(0, 10, false, ct);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, args) =>
        {
            var outcome = await HandleDeliveryAsync(args, ct);
            switch (outcome)
            {
                case DeliveryOutcome.Ack:
                    await channel.BasicAckAsync(args.DeliveryTag, multiple: false, ct);
                    break;
                case DeliveryOutcome.Requeue:
                    // Transient failure: one immediate redelivery; if it was
                    // already redelivered once, dead-letter instead of
                    // busy-looping (full delayed retry per §6.1 is Phase 5).
                    await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: !args.Redelivered, ct);
                    break;
                case DeliveryOutcome.DeadLetter:
                    // Poison message: dead-letter immediately, never requeue (§6.1).
                    await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: false, ct);
                    break;
            }
        };

        await channel.BasicConsumeAsync(ExecutionEventsQueue, autoAck: false, consumer, ct);
        await channel.BasicConsumeAsync(ApprovalEventsQueue, autoAck: false, consumer, ct);
        _logger.LogInformation("Execution event consumer connected (queues {Q1}, {Q2}).",
            ExecutionEventsQueue, ApprovalEventsQueue);

        // Stay alive until cancellation or the connection drops.
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var _ = ct.Register(() => tcs.TrySetCanceled());
        await tcs.Task;
    }

    private enum DeliveryOutcome
    {
        Ack,
        Requeue,
        DeadLetter,
    }

    private async Task<DeliveryOutcome> HandleDeliveryAsync(BasicDeliverEventArgs args, CancellationToken ct)
    {
        try
        {
            var json = Encoding.UTF8.GetString(args.Body.ToArray());
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var eventId = root.TryGetProperty("eventId", out var id) ? id.GetString() : null;
            if (eventId is not null)
            {
                if (!_seenEventIds.TryAdd(eventId, DateTime.UtcNow))
                {
                    _logger.LogDebug("Duplicate event {EventId} dropped.", eventId);
                    return DeliveryOutcome.Ack;
                }

                if (_seenEventIds.Count > 10000)
                {
                    var cutoff = DateTime.UtcNow.AddHours(-24);
                    foreach (var key in _seenEventIds.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
                    {
                        _seenEventIds.TryRemove(key, out _);
                    }
                }
            }

            using var scope = _services.CreateScope();
            var applier = scope.ServiceProvider.GetRequiredService<ExecutionEventApplier>();
            _ = await applier.ApplyAsync(root, ct);
            return DeliveryOutcome.Ack;
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Malformed event message dropped (delivery tag {Tag}).", args.DeliveryTag);
            return DeliveryOutcome.DeadLetter;
        }
        catch (Exception ex)
        {
            // Transient failure (e.g. SQL Server briefly down): requeue
            // once; a second failure dead-letters (see the handler above).
            _logger.LogWarning(ex, "Event handling failed (delivery tag {Tag}) — requeueing once.", args.DeliveryTag);
            return DeliveryOutcome.Requeue;
        }
    }
}
