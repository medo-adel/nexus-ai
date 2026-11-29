using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexus.Domain.Identity;
using Nexus.Domain.Monitoring;

namespace Nexus.Infrastructure.Persistence.Configurations;

/// <summary>RefreshToken (docs/database/02-entities.md §5.8). User-scoped, token stored as SHA-256 hash only.</summary>
public sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("RefreshTokens");
        b.HasKey(t => t.Id);
        b.Property(t => t.UserId).IsRequired();
        b.Property(t => t.TokenHash).HasColumnType("char(64)").IsRequired();
        b.Property(t => t.ExpiresAt).IsRequired();
        b.Property(t => t.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.Property(t => t.CreatedByIp).HasMaxLength(50);
        b.Property(t => t.RevokedReason).HasMaxLength(100);
        b.Property(t => t.ReplacedByTokenHash).HasColumnType("char(64)");
        b.HasIndex(t => t.TokenHash).IsUnique();
        b.HasIndex(t => new { t.UserId, t.ExpiresAt });
        b.HasIndex(t => t.ExpiresAt);
    }
}

/// <summary>
/// PasswordResetToken (Phase 3 addition — see the entity doc comment).
/// Same hashing rule as refresh tokens: only the SHA-256 hash is stored.
/// </summary>
public sealed class PasswordResetTokenConfiguration : IEntityTypeConfiguration<PasswordResetToken>
{
    public void Configure(EntityTypeBuilder<PasswordResetToken> b)
    {
        b.ToTable("PasswordResetTokens");
        b.HasKey(t => t.Id);
        b.Property(t => t.UserId).IsRequired();
        b.Property(t => t.TokenHash).HasColumnType("char(64)").IsRequired();
        b.Property(t => t.ExpiresAt).IsRequired();
        b.Property(t => t.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(t => t.TokenHash).IsUnique();
        b.HasIndex(t => new { t.UserId, t.ExpiresAt });
        b.HasOne<Domain.Identity.User>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>
/// AuditLog (docs/database/02-entities.md §10.3). Immutable: no UpdatedAt,
/// no soft-delete columns. OrganizationId nullable only for platform events.
/// </summary>
public sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("AuditLogs");
        b.HasKey(a => a.Id);
        b.Property(a => a.EventType).HasMaxLength(100).IsRequired();
        b.Property(a => a.EntityType).HasMaxLength(100);
        b.Property(a => a.DetailsJson).HasColumnType("nvarchar(max)");
        b.Property(a => a.IpAddress).HasMaxLength(50);
        b.Property(a => a.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(a => new { a.OrganizationId, a.CreatedAt });
        b.HasIndex(a => new { a.OrganizationId, a.EntityType, a.EntityId, a.CreatedAt });
        b.HasIndex(a => new { a.OrganizationId, a.EventType, a.CreatedAt });
        b.HasIndex(a => new { a.UserId, a.CreatedAt });
    }
}
