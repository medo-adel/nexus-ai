using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Identity;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Identity;

/// <summary>
/// Refresh-token rotation (docs/api/01-rest-api-contracts.md §3.1,
/// docs/database/02-entities.md §5.8). Tokens are opaque random values;
/// only the SHA-256 hash is stored. Rotated on every use; reuse of an
/// already-rotated token revokes the WHOLE family (all tokens of the user)
/// and returns null. Max lifetime 30 days.
/// </summary>
public sealed class RefreshTokenService : IRefreshTokenService
{
    private static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(30);

    private readonly NexusDbContext _context;

    public RefreshTokenService(NexusDbContext context)
    {
        _context = context;
    }

    public string GenerateToken()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');
    }

    public string HashToken(string plainToken) => HashHelper.Sha256Hex(plainToken);

    public async Task<RefreshTokenCreationResult> CreateAsync(
        Guid userId, string? createdByIp, TimeSpan? lifetime, CancellationToken ct = default)
    {
        var effectiveLifetime = lifetime.HasValue && lifetime.Value > TimeSpan.Zero && lifetime.Value <= MaxLifetime
            ? lifetime.Value
            : MaxLifetime;
        var plainToken = GenerateToken();
        var token = new RefreshToken
        {
            UserId = userId,
            TokenHash = HashToken(plainToken),
            ExpiresAt = DateTime.UtcNow.Add(effectiveLifetime),
            CreatedByIp = createdByIp,
        };
        _context.RefreshTokens.Add(token);
        await _context.SaveChangesAsync(ct);
        return new RefreshTokenCreationResult(plainToken, token);
    }

    public async Task<RefreshTokenRotationResult?> RotateAsync(
        string plainToken, string? createdByIp, CancellationToken ct = default)
    {
        var hash = HashToken(plainToken);
        var existing = await _context.RefreshTokens
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (existing is null)
        {
            return null;
        }

        // Reuse detection: the token was already rotated or revoked. Per the
        // contract this is a compromise signal — revoke the whole family.
        if (existing.RevokedAt is not null || existing.ReplacedByTokenHash is not null)
        {
            await RevokeAllForUserAsync(existing.UserId, "ReuseDetected", ct);
            return null;
        }

        if (existing.IsExpired)
        {
            return null;
        }

        var created = await CreateAsync(existing.UserId, createdByIp, MaxLifetime, ct);
        existing.RevokedAt = DateTime.UtcNow;
        existing.RevokedReason = "Rotated";
        existing.ReplacedByTokenHash = created.Token.TokenHash;
        await _context.SaveChangesAsync(ct);
        return new RefreshTokenRotationResult(created.PlainToken, created.Token);
    }

    public async Task<bool> RevokeAsync(string plainToken, string reason, CancellationToken ct = default)
    {
        var hash = HashToken(plainToken);
        var existing = await _context.RefreshTokens
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (existing is null)
        {
            return false;
        }

        if (existing.RevokedAt is null)
        {
            existing.Revoke(reason);
            await _context.SaveChangesAsync(ct);
        }

        return true;
    }

    public async Task RevokeAllForUserAsync(Guid userId, string reason, CancellationToken ct = default)
    {
        var tokens = await _context.RefreshTokens
            .IgnoreQueryFilters()
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ToListAsync(ct);
        foreach (var token in tokens)
        {
            token.Revoke(reason);
        }

        if (tokens.Count > 0)
        {
            await _context.SaveChangesAsync(ct);
        }
    }
}
