using Nexus.Domain.Common;

namespace Nexus.Domain.Messaging;

/// <summary>
/// Outbox row for reliable publishing (messaging contracts §7.2).
/// Handlers write the row in the same SaveChanges as the domain change;
/// the OutboxRelay hosted service publishes pending rows to RabbitMQ and
/// marks them sent. No global query filter: the relay reads without a
/// tenant (IgnoreQueryFilters) and the table is never read by tenant
/// handlers, so a tenant filter would only get in the relay's way.
/// </summary>
public sealed class OutboxMessage : BaseEntity
{
    public Guid? OrganizationId { get; set; }
    public string RoutingKey { get; set; } = string.Empty;
    public string Exchange { get; set; } = "nexus.events";
    public string PayloadJson { get; set; } = string.Empty;
    public string Status { get; set; } = OutboxStatuses.Pending;
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
}

public static class OutboxStatuses
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Failed = "Failed";
}
