using Nexus.Domain.Common;

namespace Nexus.Domain.Authorization;

/// <summary>
/// Join: User ↔ Role assignment within an organization
/// (docs/database/02-entities.md §5.7). OrganizationId is denormalised here
/// so the EF Core global query filter can apply. The role must belong to the
/// same OrganizationId (enforced by the application + tests).
/// </summary>
public sealed class UserRole : BaseEntity
{
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
    public Guid? AssignedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsDeleted { get; set; }

    public Role? Role { get; set; }
    public Identity.User? User { get; set; }
}
