using Nexus.Domain.Common;

namespace Nexus.Domain.Monitoring;

/// <summary>
/// Immutable audit trail (docs/database/02-entities.md §10.3).
/// Never updated or deleted by the application. OrganizationId is nullable
/// ONLY for platform events with no org (e.g. failed login before org
/// selection); every in-org event MUST set it.
/// </summary>
public sealed class AuditLog : BaseEntity
{
    public Guid? OrganizationId { get; set; }
    public Guid? UserId { get; set; }

    /// <summary>
    /// e.g. auth.login, role.assigned, user.created, organization.updated.
    /// Fixed action set: docs/api/01-rest-api-contracts.md §14.2.
    /// </summary>
    public string EventType { get; set; } = string.Empty;

    public string? EntityType { get; set; }
    public Guid? EntityId { get; set; }

    /// <summary>Structured detail (before/after values, IP). Never secrets/tokens.</summary>
    public string? DetailsJson { get; set; }

    public string? IpAddress { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
