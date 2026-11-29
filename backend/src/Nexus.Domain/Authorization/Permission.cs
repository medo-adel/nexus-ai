using Nexus.Domain.Common;

namespace Nexus.Domain.Authorization;

/// <summary>
/// Global permission catalog (docs/database/02-entities.md §5.5).
/// Seed data only — no OrganizationId, no tenant rows. The catalog changes
/// only via a seeded migration, not via the application.
/// </summary>
public sealed class Permission : BaseEntity
{
    /// <summary>Unique machine code, e.g. "users.read". Lowercase dot-notation.</summary>
    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>Module owning the permission, e.g. Identity, Organizations.</summary>
    public string Module { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<RolePermission> RolePermissions { get; set; } = new List<RolePermission>();
}
