namespace Nexus.Domain.Common;

/// <summary>Base entity: application-generated GUID primary key.</summary>
public abstract class BaseEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
}

/// <summary>
/// Standard audit columns (docs/database/02-entities.md §1.3).
/// Every tenant table carries CreatedAt/CreatedBy/UpdatedAt/UpdatedBy/
/// IsDeleted/DeletedAt unless the entity doc says otherwise.
/// All timestamps are UTC.
/// </summary>
public abstract class AuditableEntity : BaseEntity
{
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
}
