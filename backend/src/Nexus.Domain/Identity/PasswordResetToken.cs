using Nexus.Domain.Common;

namespace Nexus.Domain.Identity;

/// <summary>
/// Password-reset token (Phase 3 addition — the v1 API contract
/// docs/api/01-rest-api-contracts.md §4.6–4.7 defines the endpoints but no
/// storage table; this entity is the storage. Only the SHA-256 hash is kept,
/// never the plain token. Email delivery is out of scope in Phase 3.)
/// </summary>
public sealed class PasswordResetToken : BaseEntity
{
    public Guid UserId { get; set; }

    /// <summary>SHA-256 hash of the reset token (hex, 64 chars).</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>Reset tokens live 1 hour (Phase 3 decision; not fixed in Phase 1).</summary>
    public DateTime ExpiresAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Set when the token is used; a used token can never be reused.</summary>
    public DateTime? UsedAt { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public User? User { get; set; }

    public bool IsActive => UsedAt is null && !IsDeleted && DateTime.UtcNow < ExpiresAt;
}
