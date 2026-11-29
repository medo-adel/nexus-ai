using Nexus.Domain.Common;

namespace Nexus.Domain.Organizations;

/// <summary>
/// The tenant / customer company (docs/database/02-entities.md §5.1).
/// One row = one paying customer organization. Its Id IS the OrganizationId
/// referenced by all tenant tables.
/// </summary>
public sealed class Organization : AuditableEntity
{
    public string Name { get; set; } = string.Empty;

    /// <summary>URL-safe unique identifier, lowercase letters/digits/hyphens.</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>Organization default language: "ar" or "en". Default Arabic.</summary>
    public string DefaultLanguage { get; set; } = "ar";

    public string Timezone { get; set; } = "Africa/Cairo";

    /// <summary>Active, Suspended, PendingDeletion.</summary>
    public string Status { get; set; } = "Active";

    /// <summary>
    /// The Organization Owner (single approver by default, ADR-007).
    /// Logical FK to Users.Id.
    /// </summary>
    public Guid OwnerUserId { get; set; }

    public ICollection<OrganizationMembership> Memberships { get; set; } = new List<OrganizationMembership>();
    public ICollection<Authorization.Role> Roles { get; set; } = new List<Authorization.Role>();
}
