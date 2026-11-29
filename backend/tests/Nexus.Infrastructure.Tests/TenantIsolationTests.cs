using Xunit;
using Microsoft.EntityFrameworkCore;
using Nexus.Domain.Authorization;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Tests;

/// <summary>
/// Tenant-isolation tests (ADR-002). These MUST fail if a global query
/// filter is removed from NexusDbContext: every assertion reads through the
/// filtered DbSet/repository, and the *FilterGuard test proves the filter
/// itself is what hides the other tenant's rows.
/// </summary>
public sealed class TenantIsolationTests
{
    private readonly string _dbName = "TenantIsolation_" + Guid.NewGuid().ToString("N");

    private async Task<(TestDb.SeededOrg OrgA, TestDb.SeededOrg OrgB)> SeedTwoOrgsAsync()
    {
        await using var seedCtx = TestDb.Create(null, _dbName);
        await TestDb.SeedPermissionsAsync(seedCtx);
        var hasher = new PasswordHasherService();
        var orgA = await TestDb.SeedOrgAsync(seedCtx, "Org A", "org-a", "owner-a@example.com", hasher);
        var orgB = await TestDb.SeedOrgAsync(seedCtx, "Org B", "org-b", "owner-b@example.com", hasher);
        return (orgA, orgB);
    }

    [Fact]
    public async Task FilteredList_ReturnsOnlyOwnOrgMemberships()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        var membershipsA = new EfRepository<OrganizationMembership>(ctxA);
        var page = await membershipsA.ListAsync(null, 1, 100);

        Assert.Single(page.Items);
        Assert.Equal(orgA.Organization.Id, page.Items[0].OrganizationId);
        Assert.Equal(orgA.Owner.Id, page.Items[0].UserId);

        await using var ctxB = TestDb.Create(orgB.Organization.Id, _dbName);
        var membershipsB = new EfRepository<OrganizationMembership>(ctxB);
        var pageB = await membershipsB.ListAsync(null, 1, 100);
        Assert.Single(pageB.Items);
        Assert.Equal(orgB.Organization.Id, pageB.Items[0].OrganizationId);
    }

    [Fact]
    public async Task FilteredRead_ReturnsNullForOtherOrgRole()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();

        // Tenant A tries to read Org B's Member role by id.
        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        var rolesA = new EfRepository<Role>(ctxA);
        var roleB = await rolesA.FirstOrDefaultAsync(r => r.Id == orgB.Roles[RoleNames.Member].Id);

        Assert.Null(roleB);
    }

    [Fact]
    public async Task FilteredRead_ReturnsNullForOtherOrgOrganization()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        var orgsA = new EfRepository<Organization>(ctxA);
        var orgB = await orgsA.FirstOrDefaultAsync(o => o.Id == orgB.Organization.Id);

        Assert.Null(orgB);
    }

    [Fact]
    public async Task FilterGuard_IgnoreQueryFiltersRevealsBothOrgs()
    {
        // Proves the filter — not the seed data — is what enforces isolation:
        // the same store, read without filters, contains BOTH orgs' rows.
        var (orgA, _) = await SeedTwoOrgsAsync();

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        var filtered = await ctxA.OrganizationMemberships.CountAsync();
        var unfiltered = await ctxA.OrganizationMemberships.IgnoreQueryFilters().CountAsync();

        Assert.Equal(1, filtered);
        Assert.Equal(2, unfiltered);
    }

    [Fact]
    public async Task CrossTenantWrite_IsImpossibleBecauseRowIsNotVisible()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();

        // Tenant A attempts to rename Org B's role: it cannot even load it.
        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        var rolesA = new EfRepository<Role>(ctxA);
        var roleB = await rolesA.FirstOrDefaultAsync(r => r.Id == orgB.Roles[RoleNames.Member].Id);
        Assert.Null(roleB);

        // Org B's role is unchanged when read as tenant B.
        await using var ctxB = TestDb.Create(orgB.Organization.Id, _dbName);
        var rolesB = new EfRepository<Role>(ctxB);
        var role = await rolesB.FirstOrDefaultAsync(r => r.Id == orgB.Roles[RoleNames.Member].Id);
        Assert.NotNull(role);
        Assert.Equal(RoleNames.Member, role.Name);
    }

    [Fact]
    public async Task SoftDeletedMembership_IsHiddenByFilter()
    {
        var (orgA, _) = await SeedTwoOrgsAsync();

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        var memberships = new EfRepository<OrganizationMembership>(ctxA);
        var membership = await memberships.FirstOrDefaultAsync(m => m.UserId == orgA.Owner.Id);
        Assert.NotNull(membership);

        membership.IsDeleted = true;
        membership.DeletedAt = DateTime.UtcNow;
        await memberships.SaveChangesAsync();

        var after = await memberships.ListAsync(null, 1, 100);
        Assert.Empty(after.Items);

        var unfiltered = await ctxA.OrganizationMemberships.IgnoreQueryFilters().CountAsync();
        Assert.Equal(1, unfiltered);
    }

    [Fact]
    public async Task NoTenant_FilterMatchesNothing()
    {
        var (orgA, _) = await SeedTwoOrgsAsync();

        // A context with no tenant (Guid.Empty) must see NO tenant rows.
        await using var ctx = TestDb.Create(null, _dbName);
        var orgs = new EfRepository<Organization>(ctx);
        var found = await orgs.FirstOrDefaultAsync(o => o.Id == orgA.Organization.Id);

        Assert.Null(found);
    }

    [Fact]
    public async Task UnfilteredLookup_ExistsForLoginFlows()
    {
        // ADR-002 rule 4: the named bypass (OrgAccessService) uses the
        // *Unfiltered methods with explicit (org, user) predicates.
        var (orgA, orgB) = await SeedTwoOrgsAsync();

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        var orgsA = new EfRepository<Organization>(ctxA);
        var orgBUnfiltered = await orgsA.GetByIdUnfilteredAsync(orgB.Organization.Id);

        Assert.NotNull(orgBUnfiltered);
        Assert.Equal(orgB.Organization.Id, orgBUnfiltered.Id);
    }

    [Fact]
    public async Task UserEntity_IsGlobal_ButMembershipsAreTenantScoped()
    {
        // Users are global (no OrganizationId), so a user row IS visible
        // across tenants — but it is useless without a membership in the
        // tenant, and memberships are filtered. This test pins that design.
        var (orgA, orgB) = await SeedTwoOrgsAsync();

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        var usersA = new EfRepository<User>(ctxA);
        var ownerB = await usersA.FirstOrDefaultAsync(u => u.Id == orgB.Owner.Id);

        Assert.NotNull(ownerB); // user row visible (global entity)

        var membershipsA = new EfRepository<OrganizationMembership>(ctxA);
        var membershipB = await membershipsA.FirstOrDefaultAsync(m => m.UserId == orgB.Owner.Id);
        Assert.Null(membershipB); // ...but no membership in tenant A
    }
}
