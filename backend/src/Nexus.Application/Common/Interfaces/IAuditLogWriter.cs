namespace Nexus.Application.Common.Interfaces;

/// <summary>
/// Append-only audit writer (docs/database/02-entities.md §10.3).
/// Audit rows are never updated or deleted by the application.
/// </summary>
public interface IAuditLogWriter
{
    Task WriteAsync(
        string eventType,
        Guid? organizationId,
        Guid? userId,
        string? entityType = null,
        Guid? entityId = null,
        string? detailsJson = null,
        string? ipAddress = null,
        CancellationToken cancellationToken = default);
}
