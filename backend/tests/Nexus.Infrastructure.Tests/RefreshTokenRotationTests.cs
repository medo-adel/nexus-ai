using Xunit;
using Microsoft.EntityFrameworkCore;
using Nexus.Domain.Identity;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Tests;

/// <summary>Refresh-token rotation (API contracts §4.2): rotate-on-every-use,
/// reuse of a rotated token revokes the whole family, expired/revoked
/// tokens are rejected, lifetime is capped at 30 days.</summary>
public sealed class RefreshTokenRotationTests
{
    private readonly string _dbName = "RefreshRotation_" + Guid.NewGuid().ToString("N");

    private async Task<(NexusDbContext Context, User User)> SeedUserAsync()
    {
        var ctx = TestDb.Create(null, _dbName);
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "user@example.com",
            FullName = "Test User",
            IsActive = true,
            EmailConfirmed = true,
        };
        ctx.Users.Add(user);
        await ctx.SaveChangesAsync();
        return (ctx, user);
    }

    [Fact]
    public async Task Rotate_ReturnsNewToken_AndRevokesOld()
    {
        await using var (ctx, user) = await SeedUserAsync();
        var service = new RefreshTokenService(ctx);

        var created = await service.CreateAsync(user.Id, "127.0.0.1", null);
        var rotated = await service.RotateAsync(created.PlainToken, "127.0.0.1");

        Assert.NotNull(rotated);
        Assert.NotEqual(created.PlainToken, rotated!.PlainToken);

        var oldRow = await ctx.RefreshTokens.IgnoreQueryFilters()
            .FirstAsync(t => t.TokenHash == service.HashToken(created.PlainToken));
        Assert.NotNull(oldRow.RevokedAt);
        Assert.Equal("Rotated", oldRow.RevokedReason);
        Assert.Equal(rotated.Token.TokenHash, oldRow.ReplacedByTokenHash);
    }

    [Fact]
    public async Task ReuseOfRotatedToken_RevokesWholeFamily()
    {
        await using var (ctx, user) = await SeedUserAsync();
        var service = new RefreshTokenService(ctx);

        var created = await service.CreateAsync(user.Id, "127.0.0.1", null);
        var rotated = await service.RotateAsync(created.PlainToken, "127.0.0.1");
        Assert.NotNull(rotated);

        // Presenting the OLD token again is a compromise signal: the whole
        // family (including the freshly rotated token) must be revoked.
        var reuse = await service.RotateAsync(created.PlainToken, "127.0.0.1");
        Assert.Null(reuse);

        var family = await ctx.RefreshTokens.IgnoreQueryFilters()
            .Where(t => t.UserId == user.Id)
            .ToListAsync();
        Assert.Equal(2, family.Count);
        Assert.All(family, t =>
        {
            Assert.NotNull(t.RevokedAt);
            Assert.Equal("ReuseDetected", t.RevokedReason);
        });
    }

    [Fact]
    public async Task ExpiredToken_IsRejected()
    {
        await using var (ctx, user) = await SeedUserAsync();
        var service = new RefreshTokenService(ctx);

        var created = await service.CreateAsync(user.Id, "127.0.0.1", TimeSpan.FromDays(1));
        var row = await ctx.RefreshTokens.IgnoreQueryFilters()
            .FirstAsync(t => t.TokenHash == service.HashToken(created.PlainToken));
        row.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await ctx.SaveChangesAsync();

        var rotated = await service.RotateAsync(created.PlainToken, "127.0.0.1");
        Assert.Null(rotated);
    }

    [Fact]
    public async Task RevokedToken_IsRejected()
    {
        await using var (ctx, user) = await SeedUserAsync();
        var service = new RefreshTokenService(ctx);

        var created = await service.CreateAsync(user.Id, "127.0.0.1", null);
        var revoked = await service.RevokeAsync(created.PlainToken, "Logout");
        Assert.True(revoked);

        var rotated = await service.RotateAsync(created.PlainToken, "127.0.0.1");
        Assert.Null(rotated);
    }

    [Fact]
    public async Task UnknownToken_IsRejected()
    {
        await using var (ctx, _) = await SeedUserAsync();
        var service = new RefreshTokenService(ctx);

        var rotated = await service.RotateAsync("not-a-real-token", "127.0.0.1");
        Assert.Null(rotated);
    }

    [Fact]
    public async Task Create_LifetimeIsCappedAt30Days()
    {
        await using var (ctx, user) = await SeedUserAsync();
        var service = new RefreshTokenService(ctx);

        var created = await service.CreateAsync(user.Id, "127.0.0.1", TimeSpan.FromDays(90));

        Assert.True(created.Token.ExpiresAt <= DateTime.UtcNow.AddDays(30).AddMinutes(1));
        Assert.True(created.Token.ExpiresAt > DateTime.UtcNow.AddDays(29));
    }

    [Fact]
    public async Task RevokeAllForUser_RevokesEveryToken()
    {
        await using var (ctx, user) = await SeedUserAsync();
        var service = new RefreshTokenService(ctx);

        await service.CreateAsync(user.Id, "127.0.0.1", null);
        await service.CreateAsync(user.Id, "127.0.0.1", null);

        await service.RevokeAllForUserAsync(user.Id, "PasswordChanged");

        var tokens = await ctx.RefreshTokens.IgnoreQueryFilters()
            .Where(t => t.UserId == user.Id)
            .ToListAsync();
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, t =>
        {
            Assert.NotNull(t.RevokedAt);
            Assert.Equal("PasswordChanged", t.RevokedReason);
        });
    }
}
