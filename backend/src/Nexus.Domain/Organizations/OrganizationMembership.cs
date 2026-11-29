using Nexus.Domain.Common;

namespace Nexus.Domain.Organizations;

/// <summary>
/// User ↔ Organization link (docs/database/02-entities.md §5.3).
/// A user with no Active row here cannot access the org.
/// </summary>
public sealed class OrganizationMembership : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }

    /// <summary>Active, Invited, Suspended, Removed. Only Active members can act.</summary>
    public string Status { get; set; } = "Active";

    /// <summary>Set when status becomes Active. Null while Invited.</summary>
    public DateTime? JoinedAt { get; set; }

    public Guid? InvitedBy { get; set; }

    public Organization? Organization { get; set; }
    public Identity.User? User { get; set; }

    public bool IsActiveMember => Status == "Active" && !IsDeleted;
}
