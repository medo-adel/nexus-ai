using Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Services;
using Nexus.Application.Identity.Commands;
using Nexus.Application.Organizations.Users.Commands;
using Nexus.Domain.Authorization;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Monitoring;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Tests;

/// <summary>Audit-log tests (§14.2): login, role change and membership
/// change are recorded with who / what / when / in which org.</summary>
public sealed class AuditLogTests
{
    private readonly string _dbName = "AuditLog_" + Guid.NewGuid().ToString("N");

    private static JwtTokenService TestJwt() =>
        new(Options.Create(new JwtOptions
        {
            Secret = "test-secret-that-is-at-least-32-chars-long-0123456789",
            Issuer = "nexus-ai",
            Audience = "nexus-ai",
            AccessTokenMinutes = 15,
        }));

    private static OrgAccessService Access(NexusDbContext ctx) => new(
        new EfRepository<OrganizationMembership>(ctx),
        new EfRepository<UserRole>(ctx),
        new EfRepository<Role>(ctx),
        new EfRepository<RolePermission>(ctx),
        new EfRepository<Permission>(ctx));

    [Fact]
    public async Task Login_WritesAuditLog_WithOrgAndUser()
    {
        await using var seedCtx = TestDb.Create(null, _dbName);
        await TestDb.SeedPermissionsAsync(seedCtx);
        var hasher = new PasswordHasherService();
        var orgA = await TestDb.SeedOrgAsync(seedCtx, "Org A", "org-a", "owner-a@example.com", hasher);

        // Handlers run in the tenant's context (as they would under the API).
        await using var ctx = TestDb.Create(orgA.Organization.Id, _dbName);
        var handler = new LoginCommandHandler(
            new EfRepository<User>(ctx),
            new EfRepository<Organization>(ctx),
            Access(ctx),
            TestJwt(),
            new RefreshTokenService(ctx),
            hasher,
            new AuditLogWriter(ctx, new StaticCurrentTenant()));

        var result = await handler.Handle(
            new LoginCommand("owner-a@example.com", "Owner1234", null, "127.0.0.1"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.NotEmpty(result.Value!.AccessToken);

        var audit = await ctx.AuditLogs.IgnoreQueryFilters()
            .FirstOrDefaultAsync(a => a.EventType == "auth.login");
        Assert.NotNull(audit);
        Assert.Equal(orgA.Organization.Id, audit.OrganizationId);
        Assert.Equal(orgA.Owner.Id, audit.UserId);
        Assert.Equal("127.0.0.1", audit.IpAddress);
    }

    [Fact]
    public async Task RoleAssignment_WritesAuditLog_WithOrgAndActor()
    {
        await using var seedCtx = TestDb.Create(null, _dbName);
        await TestDb.SeedPermissionsAsync(seedCtx);
        var hasher = new PasswordHasherService();
        var orgA = await TestDb.SeedOrgAsync(seedCtx, "Org A", "org-a", "owner-a@example.com", hasher);
        var member = await TestDb.SeedMemberAsync(seedCtx, orgA, "member-a@example.com", RoleNames.Member, hasher);

        await using var ctx = TestDb.Create(orgA.Organization.Id, _dbName);
        var handler = new AssignRoleCommandHandler(
            new EfRepository<User>(ctx),
            new EfRepository<Organization>(ctx),
            new EfRepository<OrganizationMembership>(ctx),
            new EfRepository<Role>(ctx),
            new EfRepository<UserRole>(ctx),
            new AuditLogWriter(ctx, new StaticCurrentTenant()));

        var result = await handler.Handle(
            new AssignRoleCommand(orgA.Organization.Id, member.Id, orgA.Owner.Id, RoleNames.Viewer),
            CancellationToken.None);

        Assert.True(result.IsSuccess);

        var audit = await ctx.AuditLogs.IgnoreQueryFilters()
            .FirstOrDefaultAsync(a => a.EventType == "role.assigned");
        Assert.NotNull(audit);
        Assert.Equal(orgA.Organization.Id, audit.OrganizationId);
        Assert.Equal(orgA.Owner.Id, audit.UserId);
        Assert.Equal(member.Id, audit.EntityId);
        Assert.Contains("Viewer", audit.DetailsJson ?? string.Empty);
    }

    [Fact]
    public async Task AuditLogWriter_FallsBackToTenant_WhenArgsAreNull()
    {
        await using var ctx = TestDb.Create(null, _dbName);
        var orgId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var writer = new AuditLogWriter(ctx, new StaticCurrentTenant(userId, orgId));

        await writer.WriteAsync("organization.updated", null, null, "Organization", orgId, null, "127.0.0.1");

        var audit = await ctx.AuditLogs.IgnoreQueryFilters().FirstOrDefaultAsync();
        Assert.NotNull(audit);
        Assert.Equal(orgId, audit.OrganizationId);
        Assert.Equal(userId, audit.UserId);
    }
}
