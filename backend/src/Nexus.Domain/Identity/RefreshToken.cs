using Nexus.Domain.Common;

namespace Nexus.Domain.Identity;

/// <summary>
/// JWT refresh-token rotation (docs/database/02-entities.md §5.8).
/// One row per issued refresh token; deleted when used (replaced by its
/// successor), revoked, or expired. User-scoped only — no OrganizationId.
/// The plain token is never stored, only its SHA-256 hash.
/// </summary>
public sealed class RefreshToken : BaseEntity
{
    public Guid UserId { get; set; }

    /// <summary>SHA-256 hash of the token (hex, 64 chars). Unique.</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>Max 30 days from issue.</summary>
    public DateTime ExpiresAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? CreatedByIp { get; set; }

    public DateTime? RevokedAt { get; set; }

    /// <summary>e.g. Logout, Rotated, ReuseDetected, PasswordChanged.</summary>
    public string? RevokedReason { get; set; }

    /// <summary>
    /// Hash of the successor token after rotation. Enables reuse detection:
    /// if a rotated token is presented again, the whole family is revoked.
    /// </summary>
    public string? ReplacedByTokenHash { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public User? User { get; set; }

    /// <summary>True while the token may still be used for rotation.</summary>
    public bool IsActive => RevokedAt is null && !IsDeleted && DateTime.UtcNow < ExpiresAt;

    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;

    public void Revoke(string reason, DateTime? atUtc = null)
    {
        RevokedAt = atUtc ?? DateTime.UtcNow;
        RevokedReason = reason;
    }
}
