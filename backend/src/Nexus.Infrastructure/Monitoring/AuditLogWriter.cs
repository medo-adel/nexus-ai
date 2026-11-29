using System.Text.Json;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Monitoring;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Monitoring;

/// <summary>
/// Append-only audit writer. Writes go through the same DbContext (and the
/// same transaction as the handler's SaveChanges when the handler saves after
/// writing — in practice the writer saves immediately so the audit row is
/// never lost if the handler forgets to save). Never updates/deletes.
/// </summary>
public sealed class AuditLogWriter : IAuditLogWriter
{
    private readonly NexusDbContext _context;
    private readonly ICurrentTenant _tenant;

    public AuditLogWriter(NexusDbContext context, ICurrentTenant tenant)
    {
        _context = context;
        _tenant = tenant;
    }

    public async Task WriteAsync(
        string eventType,
        Guid? organizationId,
        Guid? userId,
        string? entityType = null,
        Guid? entityId = null,
        string? detailsJson = null,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        // Never log secrets/tokens: callers pass structured details only.
        _context.AuditLogs.Add(new AuditLog
        {
            EventType = eventType,
            OrganizationId = organizationId ?? _tenant.OrganizationId,
            UserId = userId ?? _tenant.UserId,
            EntityType = entityType,
            EntityId = entityId,
            DetailsJson = detailsJson,
            IpAddress = ipAddress,
        });
        await _context.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>JSON helper for audit details (keeps handlers terse).</summary>
public static class AuditDetails
{
    public static string Json(object value) => JsonSerializer.Serialize(value);
}
