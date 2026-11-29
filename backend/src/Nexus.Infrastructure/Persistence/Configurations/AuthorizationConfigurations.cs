using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexus.Domain.Authorization;
using Nexus.Domain.Organizations;

namespace Nexus.Infrastructure.Persistence.Configurations;

/// <summary>Role (docs/database/02-entities.md §5.4). Per-org, unique name per org.</summary>
public sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> b)
    {
        b.ToTable("Roles");
        b.HasKey(r => r.Id);
        b.Property(r => r.OrganizationId).IsRequired();
        b.Property(r => r.Name).HasMaxLength(100).IsRequired();
        b.Property(r => r.Description).HasMaxLength(500);
        b.Property(r => r.IsSystem).HasDefaultValue(false).IsRequired();
        b.Property(r => r.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(r => new { r.OrganizationId, r.Name }).IsUnique().HasFilter("[IsDeleted] = 0");
        b.HasIndex(r => new { r.OrganizationId, r.IsSystem });
        b.HasMany(r => r.RolePermissions).WithOne(rp => rp.Role).HasForeignKey(rp => rp.RoleId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(r => r.UserRoles).WithOne(ur => ur.Role).HasForeignKey(ur => ur.RoleId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>Permission (docs/database/02-entities.md §5.5). Global seed catalog.</summary>
public sealed class PermissionConfiguration : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> b)
    {
        b.ToTable("Permissions");
        b.HasKey(p => p.Id);
        b.Property(p => p.Code).HasMaxLength(100).IsRequired();
        b.Property(p => p.Name).HasMaxLength(200).IsRequired();
        b.Property(p => p.Description).HasMaxLength(500);
        b.Property(p => p.Module).HasMaxLength(50).IsRequired();
        b.Property(p => p.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(p => p.Code).IsUnique();
        b.HasIndex(p => new { p.Module, p.Code });
        b.HasMany(p => p.RolePermissions).WithOne(rp => rp.Permission).HasForeignKey(rp => rp.PermissionId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>RolePermission (docs/database/02-entities.md §5.6). Composite PK, no OrganizationId.</summary>
public sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> b)
    {
        b.ToTable("RolePermissions");
        b.HasKey(rp => new { rp.RoleId, rp.PermissionId });
        b.Property(rp => rp.GrantedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(rp => new { rp.PermissionId, rp.RoleId });
    }
}

/// <summary>UserRole (docs/database/02-entities.md §5.7). OrganizationId denormalised for the filter.</summary>
public sealed class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> b)
    {
        b.ToTable("UserRoles");
        b.HasKey(ur => ur.Id);
        b.Property(ur => ur.OrganizationId).IsRequired();
        b.Property(ur => ur.UserId).IsRequired();
        b.Property(ur => ur.RoleId).IsRequired();
        b.Property(ur => ur.AssignedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.Property(ur => ur.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(ur => new { ur.OrganizationId, ur.UserId, ur.RoleId }).IsUnique().HasFilter("[IsDeleted] = 0");
        b.HasIndex(ur => new { ur.OrganizationId, ur.UserId });
        b.HasOne<Organization>().WithMany().HasForeignKey(ur => ur.OrganizationId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Domain.Identity.User>().WithMany().HasForeignKey(ur => ur.UserId).OnDelete(DeleteBehavior.NoAction);
    }
}
