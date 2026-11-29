using Nexus.Domain.Authorization;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Common.Interfaces;

/// <summary>Creates and validates JWT access tokens.</summary>
public interface IJwtTokenService
{
    /// <summary>Creates a short-lived access token for the user in the given org.</summary>
    (string Token, DateTime ExpiresAtUtc) CreateAccessToken(
        User user,
        Guid organizationId,
        IReadOnlyList<string> roles,
        IReadOnlyList<string> permissions,
        string organizationDefaultLanguage = "ar");
}

/// <summary>
/// Refresh-token rotation (docs/api/01-rest-api-contracts.md §3.1):
/// a refresh token is rotated on every use; reuse of a rotated token revokes
/// the whole token family for that user.
/// </summary>
public interface IRefreshTokenService
{
    /// <summary>Generates a new opaque refresh token (plain value, shown once).</summary>
    string GenerateToken();

    /// <summary>SHA-256 hex hash of a plain refresh token (what is stored).</summary>
    string HashToken(string plainToken);

    /// <summary>Creates and stores a refresh-token row. Max lifetime 30 days.</summary>
    Task<RefreshTokenCreationResult> CreateAsync(
        Guid userId,
        string? createdByIp,
        TimeSpan? lifetime,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Rotates the presented token: returns the new token, or null when the
    /// presented token is unknown / expired / revoked. When the presented
    /// token was already rotated (reuse), the whole family is revoked first
    /// and null is returned.
    /// </summary>
    Task<RefreshTokenRotationResult?> RotateAsync(
        string plainToken,
        string? createdByIp,
        CancellationToken cancellationToken = default);

    /// <summary>Revokes one token (logout). Returns false when unknown.</summary>
    Task<bool> RevokeAsync(string plainToken, string reason, CancellationToken cancellationToken = default);

    /// <summary>Revokes every refresh token of the user (logout-all, password change).</summary>
    Task RevokeAllForUserAsync(Guid userId, string reason, CancellationToken cancellationToken = default);
}

/// <summary>Result of creating a refresh token: the plain value (shown once) + its row.</summary>
public sealed record RefreshTokenCreationResult(string PlainToken, RefreshToken Token);

/// <summary>Result of a successful rotation: the new token + its row.</summary>
public sealed record RefreshTokenRotationResult(string PlainToken, RefreshToken Token);
