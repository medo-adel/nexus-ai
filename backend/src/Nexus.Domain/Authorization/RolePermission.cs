namespace Nexus.Domain.Authorization;

/// <summary>
/// Join: Role ↔ Permission grant (docs/database/02-entities.md §5.6).
/// Composite PK (RoleId, PermissionId). No OrganizationId column — tenancy is
/// inherited from Roles.OrganizationId; every query must join through Roles.
/// </summary>
public sealed class RolePermission
{
    public Guid RoleId { get; set; }
    public Guid PermissionId { get; set; }
    public DateTime GrantedAt { get; set; } = DateTime.UtcNow;
    public Guid? GrantedBy { get; set; }

    public Role? Role { get; set; }
    public Permission? Permission { get; set; }
}
