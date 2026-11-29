using Microsoft.EntityFrameworkCore;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Authorization;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Persistence;
using Nexus.Infrastructure.Persistence.Seed;

namespace Nexus.Infrastructure.Tests;

/// <summary>Shared in-memory (EF Core InMemory provider) test database helpers.
///
/// Tests run WITHOUT Docker / SQL Server. SQL Server integration is verified
/// on Mohamed's device (see docs/handover/phase3.md).
/// </summary>
internal static class TestDb
{
    internal static NexusDbContext Create(Guid? organizationId, string databaseName)
    {
        var options = new DbContextOptionsBuilder<NexusDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;
        return new NexusDbContext(options, new StaticCurrentTenant(organizationId: organizationId));
    }

    internal static Task SeedPermissionsAsync(NexusDbContext context, CancellationToken ct = default) =>
        PermissionSeed.SeedAsync(context, ct);

    internal sealed record SeededOrg(
        Organization Organization,
        User Owner,
        IReadOnlyDictionary<string, Role> Roles);

    /// <summary>Seeds one org + owner + Active membership + 4 system roles with grants.</summary>
    internal static async Task<SeededOrg> SeedOrgAsync(
        NexusDbContext context, string name, string slug, string ownerEmail, IPasswordHasherService hasher)
    {
        var org = new Organization
        {
            Id = Guid.NewGuid(),
            Name = name,
            Slug = slug,
            DefaultLanguage = "ar",
            Timezone = "Africa/Cairo",
            Status = "Active",
        };
        var owner = new User
        {
            Id = Guid.NewGuid(),
            Email = ownerEmail,
            FullName = name + " Owner",
            IsActive = true,
            EmailConfirmed = true,
        };
        owner.PasswordHash = hasher.HashPassword(owner, "Owner1234");
        org.OwnerUserId = owner.Id;

        context.Organizations.Add(org);
        context.Users.Add(owner);
        context.OrganizationMemberships.Add(new OrganizationMembership
        {
            Id = Guid.NewGuid(),
            OrganizationId = org.Id,
            UserId = owner.Id,
            Status = "Active",
            JoinedAt = DateTime.UtcNow,
        });

        var roles = new Dictionary<string, Role>();
        foreach (var roleName in RoleNames.All)
        {
            var role = new Role
            {
                Id = Guid.NewGuid(),
                OrganizationId = org.Id,
                Name = roleName,
                Description = roleName,
                IsSystem = true,
            };
            context.Roles.Add(role);
            roles[roleName] = role;

            var permissionCodes = PermissionCatalog.PermissionsForRole(roleName);
            var permissionIds = permissionCodes.Contains("*")
                ? await context.Permissions.Select(p => p.Id).ToListAsync()
                : await context.Permissions
                    .Where(p => permissionCodes.Contains(p.Code))
                    .Select(p => p.Id)
                    .ToListAsync();
            foreach (var permissionId in permissionIds)
            {
                context.RolePermissions.Add(new RolePermission
                {
                    RoleId = role.Id,
                    PermissionId = permissionId,
                });
            }
        }

        context.UserRoles.Add(new UserRole
        {
            Id = Guid.NewGuid(),
            OrganizationId = org.Id,
            UserId = owner.Id,
            RoleId = roles[RoleNames.Owner].Id,
        });

        await context.SaveChangesAsync();
        return new SeededOrg(org, owner, roles);
    }

    /// <summary>Adds a second user to an org with the given role.</summary>
    internal static async Task<User> SeedMemberAsync(
        NexusDbContext context, SeededOrg org, string email, string roleName, IPasswordHasherService hasher)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            FullName = email + " User",
            IsActive = true,
            EmailConfirmed = true,
        };
        user.PasswordHash = hasher.HashPassword(user, "Member1234");
        context.Users.Add(user);
        context.OrganizationMemberships.Add(new OrganizationMembership
        {
            Id = Guid.NewGuid(),
            OrganizationId = org.Organization.Id,
            UserId = user.Id,
            Status = "Active",
            JoinedAt = DateTime.UtcNow,
        });
        context.UserRoles.Add(new UserRole
        {
            Id = Guid.NewGuid(),
            OrganizationId = org.Organization.Id,
            UserId = user.Id,
            RoleId = org.Roles[roleName].Id,
        });
        await context.SaveChangesAsync();
        return user;
    }
}
