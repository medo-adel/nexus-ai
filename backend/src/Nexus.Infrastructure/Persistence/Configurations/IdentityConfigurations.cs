using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexus.Domain.Organizations;

namespace Nexus.Infrastructure.Persistence.Configurations;

/// <summary>Organization (docs/database/02-entities.md §5.1). The row's own Id is the tenant key.</summary>
public sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> b)
    {
        b.ToTable("Organizations");
        b.HasKey(o => o.Id);
        b.Property(o => o.Name).HasMaxLength(200).IsRequired();
        b.Property(o => o.Slug).HasMaxLength(100).IsRequired();
        b.Property(o => o.DefaultLanguage).HasColumnType("char(2)").HasDefaultValue("ar").IsRequired();
        b.Property(o => o.Timezone).HasMaxLength(100).HasDefaultValue("Africa/Cairo").IsRequired();
        b.Property(o => o.Status).HasMaxLength(50).HasDefaultValue("Active").IsRequired();
        b.Property(o => o.OwnerUserId).IsRequired();
        b.Property(o => o.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(o => o.Slug).IsUnique();
        b.HasIndex(o => new { o.Status, o.CreatedAt });
        b.HasMany(o => o.Memberships).WithOne(m => m.Organization).HasForeignKey(m => m.OrganizationId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(o => o.Roles).WithOne(r => r.Organization).HasForeignKey(r => r.OrganizationId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>User (docs/database/02-entities.md §5.2). Global identity — no OrganizationId.</summary>
public sealed class UserConfiguration : IEntityTypeConfiguration<Domain.Identity.User>
{
    public void Configure(EntityTypeBuilder<Domain.Identity.User> b)
    {
        b.ToTable("Users");
        b.HasKey(u => u.Id);
        b.Property(u => u.Email).HasMaxLength(320).IsRequired();
        b.Property(u => u.PasswordHash).IsRequired();
        b.Property(u => u.FullName).HasMaxLength(200).IsRequired();
        b.Property(u => u.PreferredLanguage).HasColumnType("char(2)");
        b.Property(u => u.Timezone).HasMaxLength(100);
        b.Property(u => u.IsActive).HasDefaultValue(true).IsRequired();
        b.Property(u => u.EmailConfirmed).HasDefaultValue(false).IsRequired();
        b.Property(u => u.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(u => u.Email).IsUnique();
        b.HasIndex(u => new { u.IsActive, u.CreatedAt });
        b.HasMany(u => u.Memberships).WithOne(m => m.User).HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(u => u.RefreshTokens).WithOne(t => t.User).HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>OrganizationMembership (docs/database/02-entities.md §5.3).</summary>
public sealed class OrganizationMembershipConfiguration : IEntityTypeConfiguration<OrganizationMembership>
{
    public void Configure(EntityTypeBuilder<OrganizationMembership> b)
    {
        b.ToTable("OrganizationMemberships");
        b.HasKey(m => m.Id);
        b.Property(m => m.OrganizationId).IsRequired();
        b.Property(m => m.UserId).IsRequired();
        b.Property(m => m.Status).HasMaxLength(50).HasDefaultValue("Active").IsRequired();
        b.Property(m => m.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(m => new { m.OrganizationId, m.UserId }).IsUnique().HasFilter("[IsDeleted] = 0");
        b.HasIndex(m => new { m.UserId, m.OrganizationId });
        b.HasIndex(m => new { m.OrganizationId, m.Status });
    }
}
