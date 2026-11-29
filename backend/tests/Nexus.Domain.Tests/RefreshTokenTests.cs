using Xunit;
using Nexus.Domain.Identity;

namespace Nexus.Domain.Tests;

/// <summary>RefreshToken entity invariants (docs/database/02-entities.md §5.8).</summary>
public sealed class RefreshTokenTests
{
    private static RefreshToken FreshToken() => new()
    {
        UserId = Guid.NewGuid(),
        TokenHash = new string('a', 64),
        ExpiresAt = DateTime.UtcNow.AddDays(30),
    };

    [Fact]
    public void FreshToken_IsActive_AndNotExpired()
    {
        var token = FreshToken();

        Assert.True(token.IsActive);
        Assert.False(token.IsExpired);
    }

    [Fact]
    public void Revoke_SetsRevokedAtAndReason_AndDeactivates()
    {
        var token = FreshToken();

        token.Revoke("Logout");

        Assert.False(token.IsActive);
        Assert.NotNull(token.RevokedAt);
        Assert.Equal("Logout", token.RevokedReason);
    }

    [Fact]
    public void ExpiredToken_IsNotActive()
    {
        var token = FreshToken();
        token.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);

        Assert.True(token.IsExpired);
        Assert.False(token.IsActive);
    }

    [Fact]
    public void DoubleRevoke_KeepsFirstReason()
    {
        var token = FreshToken();

        token.Revoke("Rotated");
        token.Revoke("ReuseDetected");

        Assert.Equal("Rotated", token.RevokedReason);
    }
}
