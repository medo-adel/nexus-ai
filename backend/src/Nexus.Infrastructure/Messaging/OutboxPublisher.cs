using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Messaging;

namespace Nexus.Infrastructure.Messaging;

/// <summary>
/// Outbox-backed publisher (messaging contracts §7.2). Handlers call
/// this; the row is written in the caller's SaveChanges (same DbContext,
/// same unit of work as the domain change), and the OutboxRelay
/// publishes it to RabbitMQ afterwards. A broker outage never loses a
/// command or event — the row stays Pending until the relay succeeds.
/// </summary>
public sealed class OutboxPublisher : IExecutionCommandPublisher
{
    private readonly IRepository<OutboxMessage> _outbox;

    public OutboxPublisher(IRepository<OutboxMessage> outbox)
    {
        _outbox = outbox;
    }

    public async Task PublishAsync(
        string routingKey,
        string payloadJson,
        Guid? organizationId,
        string exchange = "nexus.events",
        CancellationToken ct = default)
    {
        await _outbox.AddAsync(new OutboxMessage
        {
            OrganizationId = organizationId,
            RoutingKey = routingKey,
            Exchange = exchange,
            PayloadJson = payloadJson,
            Status = OutboxStatuses.Pending,
        }, ct);
    }
}
