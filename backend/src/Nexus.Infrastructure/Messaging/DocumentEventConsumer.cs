using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexus.Application.Common.Interfaces;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Nexus.Infrastructure.Messaging;

/// <summary>
/// RabbitMQ consumer for the .NET API document-event queue (messaging
/// contracts §2.2): <c>nexus.api.document-events</c> on nexus.events,
/// bindings <c>document.*</c> and <c>knowledge.asked</c>. Prefetch 10.
/// Ack only after the state change is durably stored; malformed messages
/// are rejected without requeue (dead-lettered).
/// Phase 5: duplicate eventIds are dropped via the Redis-backed
/// <see cref="IEventDedupStore"/> (contract key
/// <c>nexus:dedup:event:{eventId}</c>, TTL 24h) — this is the Phase 4
/// open issue "event dedup in-memory → Redis" implemented for the
/// document-event stream. The execution-event consumer still uses its
/// in-memory dedup (carried forward as open).
/// The broker being down never crashes startup: the loop reconnects
/// with back-off and logs loudly.
/// </summary>
public sealed class DocumentEventConsumer : BackgroundService
{
    private const string EventsExchange = "nexus.events";
    private const string DocumentEventsQueue = "nexus.api.document-events";

    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DocumentEventConsumer> _logger;

    public DocumentEventConsumer(
        IServiceProvider services,
        IConfiguration configuration,
        ILogger<DocumentEventConsumer> logger)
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
                    "Document event consumer disconnected — reconnecting in 10s. " +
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
            Port = int.TryParse(_configuration["Nexus:RabbitMqPort"], out var port) ? port : 5672,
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
        await channel.QueueDeclareAsync(DocumentEventsQueue, durable: true, exclusive: false,
            autoDelete: false, arguments: deadLetterArgs, cancellationToken: ct);
        await channel.QueueBindAsync(DocumentEventsQueue, EventsExchange, "document.*", cancellationToken: ct);
        await channel.QueueBindAsync(DocumentEventsQueue, EventsExchange, "knowledge.asked", cancellationToken: ct);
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
                    await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: !args.Redelivered, ct);
                    break;
                case DeliveryOutcome.DeadLetter:
                    await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: false, ct);
                    break;
            }
        };

        await channel.BasicConsumeAsync(DocumentEventsQueue, autoAck: false, consumer, ct);
        _logger.LogInformation("Document event consumer connected (queue {Queue}).", DocumentEventsQueue);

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
                using var scope = _services.CreateScope();
                var dedup = scope.ServiceProvider.GetRequiredService<IEventDedupStore>();
                if (!await dedup.TryMarkSeenAsync(eventId, ct))
                {
                    _logger.LogDebug("Duplicate event {EventId} dropped (Redis dedup).", eventId);
                    return DeliveryOutcome.Ack;
                }
            }

            using var applyScope = _services.CreateScope();
            var applier = applyScope.ServiceProvider.GetRequiredService<DocumentEventApplier>();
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
            _logger.LogWarning(ex, "Event handling failed (delivery tag {Tag}) — requeueing once.", args.DeliveryTag);
            return DeliveryOutcome.Requeue;
        }
    }
}
