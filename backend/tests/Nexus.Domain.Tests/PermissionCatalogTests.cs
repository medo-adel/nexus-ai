using Xunit;
using Nexus.Domain.Authorization;

namespace Nexus.Domain.Tests;

/// <summary>Permission catalog rules (API contracts §3.3, §5.8, §5.12):
/// Owner holds "*", Admin holds everything except organizations.delete,
/// Member is a working set, Viewer is read-only WITHOUT users.read.</summary>
public sealed class PermissionCatalogTests
{
    [Fact]
    public void Owner_HoldsWildcard()
    {
        var permissions = PermissionCatalog.PermissionsForRole(RoleNames.Owner);

        Assert.Contains("*", permissions);
    }

    [Fact]
    public void Admin_HoldsEverything_ExceptOrganizationsDelete()
    {
        var permissions = PermissionCatalog.PermissionsForRole(RoleNames.Admin);

        Assert.DoesNotContain(PermissionCatalog.OrganizationsDelete, permissions);
        Assert.Contains(PermissionCatalog.UsersRead, permissions);
        Assert.Contains(PermissionCatalog.UsersDelete, permissions);
        Assert.Contains(PermissionCatalog.RolesAssign, permissions);
    }

    [Fact]
    public void Member_CannotManageUsers()
    {
        var permissions = PermissionCatalog.PermissionsForRole(RoleNames.Member);

        Assert.DoesNotContain(PermissionCatalog.UsersDelete, permissions);
        Assert.DoesNotContain(PermissionCatalog.UsersInvite, permissions);
        Assert.DoesNotContain(PermissionCatalog.RolesAssign, permissions);
    }

    [Fact]
    public void Viewer_IsReadOnly_AndLacksUsersRead()
    {
        var permissions = PermissionCatalog.PermissionsForRole(RoleNames.Viewer);

        Assert.DoesNotContain(PermissionCatalog.UsersRead, permissions);
        Assert.DoesNotContain(PermissionCatalog.UsersUpdate, permissions);
        Assert.DoesNotContain(PermissionCatalog.OrganizationsDelete, permissions);
        Assert.Contains(PermissionCatalog.OrganizationsRead, permissions);
    }

    [Fact]
    public void UnknownRole_HoldsNothing()
    {
        var permissions = PermissionCatalog.PermissionsForRole("SuperUser");

        Assert.Empty(permissions);
    }

    [Fact]
    public void Catalog_ContainsEveryPermissionUsedByControllers()
    {
        var codes = PermissionCatalog.AllPermissions.Select(p => p.Code).ToHashSet();

        Assert.Contains(PermissionCatalog.UsersRead, codes);
        Assert.Contains(PermissionCatalog.UsersInvite, codes);
        Assert.Contains(PermissionCatalog.UsersDelete, codes);
        Assert.Contains(PermissionCatalog.RolesRead, codes);
        Assert.Contains(PermissionCatalog.RolesAssign, codes);
        Assert.Contains(PermissionCatalog.OrganizationsRead, codes);
        Assert.Contains(PermissionCatalog.OrganizationsUpdate, codes);
        Assert.Contains(PermissionCatalog.OrganizationsDelete, codes);
        Assert.Contains(PermissionCatalog.OrganizationsSettingsUpdate, codes);
    }
}
