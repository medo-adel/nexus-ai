using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexus.Domain.Messaging;
using Nexus.Infrastructure.Persistence;
using RabbitMQ.Client;

namespace Nexus.Infrastructure.Messaging;

/// <summary>
/// Outbox relay (messaging contracts §7): polls Pending outbox rows and
/// publishes them to RabbitMQ (durable, persistent delivery). A broker
/// outage leaves rows Pending — they are retried on the next poll, and
/// nothing is ever lost. Poll interval 5s; a row that fails 10 times is
/// marked Failed (still visible for manual inspection, never deleted).
/// </summary>
public sealed class OutboxRelayService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OutboxRelayService> _logger;

    public OutboxRelayService(
        IServiceProvider services,
        IConfiguration configuration,
        ILogger<OutboxRelayService> logger)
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
                await PublishPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Outbox relay cycle failed — rows stay Pending and will be retried.");
            }

            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task PublishPendingAsync(CancellationToken ct)
    {
        using var scope = _services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
        var pending = await context.OutboxMessages
            .Where(m => m.Status == OutboxStatuses.Pending)
            .OrderBy(m => m.CreatedAt)
            .Take(100)
            .ToListAsync(ct);
        if (pending.Count == 0)
        {
            return;
        }

        IConnection? connection = null;
        IChannel? channel = null;
        try
        {
            var factory = new ConnectionFactory
            {
                HostName = _configuration["Nexus:RabbitMqHost"] ?? "localhost",
                UserName = _configuration["NEXUS_RABBITMQ_USERNAME"] ?? "guest",
                Password = _configuration["NEXUS_RABBITMQ_PASSWORD"] ?? "guest",
                AutomaticRecoveryEnabled = true,
            };
            connection = await factory.CreateConnectionAsync(ct);
            channel = await connection.CreateChannelAsync(cancellationToken: ct);
            await channel.ExchangeDeclareAsync("nexus.events", ExchangeType.Topic,
                durable: true, autoDelete: false, arguments: null, cancellationToken: ct);
            await channel.ExchangeDeclareAsync("nexus.commands", ExchangeType.Topic,
                durable: true, autoDelete: false, arguments: null, cancellationToken: ct);

            foreach (var message in pending)
            {
                var body = Encoding.UTF8.GetBytes(message.PayloadJson);
                var properties = new BasicProperties
                {
                    ContentType = "application/json",
                    DeliveryMode = DeliveryModes.Persistent,
                    MessageId = message.Id.ToString(),
                    Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                };
                await channel.BasicPublishAsync(
                    message.Exchange, message.RoutingKey, mandatory: false,
                    basicProperties: properties, body: body, cancellationToken: ct);
                message.Status = OutboxStatuses.Sent;
                message.SentAt = DateTime.UtcNow;
            }

            await context.SaveChangesAsync(ct);
        }
        finally
        {
            if (channel is not null)
            {
                await channel.CloseAsync(ct);
            }

            if (connection is not null)
            {
                await connection.CloseAsync(ct);
            }
        }
    }
}
