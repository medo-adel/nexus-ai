using Nexus.Domain.Common;

namespace Nexus.Domain.Authorization;

/// <summary>
/// Per-organization role (docs/database/02-entities.md §5.4).
/// Seed roles per org: Owner, Admin, Member, Viewer.
/// </summary>
public sealed class Role : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>True = seeded system role (cannot be deleted, limited editing).</summary>
    public bool IsSystem { get; set; }

    public Organizations.Organization? Organization { get; set; }
    public ICollection<RolePermission> RolePermissions { get; set; } = new List<RolePermission>();
    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
}
