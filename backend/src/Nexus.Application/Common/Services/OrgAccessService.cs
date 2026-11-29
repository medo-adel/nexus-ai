using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Authorization;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Common.Services;

/// <summary>
/// Resolves a user's roles/permissions inside one organization, and their
/// default organization. Used by the Identity handlers (login, refresh, me)
/// and by the JWT claims.
///
/// TENANT-RESOLUTION BYPASS (ADR-002 rule 4): login/refresh run BEFORE any
/// tenant exists, so the fail-closed query filters would hide every row.
/// This service therefore reads through the *Unfiltered repository methods,
/// but every query pins an explicit (OrganizationId, UserId) predicate, so
/// it is scoped by construction and cannot leak another org's rows. The
/// bypass is confined to this one named service and is covered by tests.
/// </summary>
public interface IOrgAccessService
{
    Task<OrganizationMembership?> GetActiveMembershipAsync(Guid userId, Guid organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetRoleNamesAsync(Guid userId, Guid organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetPermissionsAsync(Guid userId, Guid organizationId, CancellationToken ct = default);
    Task<Guid?> GetDefaultOrganizationIdAsync(Guid userId, CancellationToken ct = default);
}

public sealed class OrgAccessService : IOrgAccessService
{
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IRepository<Role> _roles;
    private readonly IRepository<RolePermission> _rolePermissions;
    private readonly IRepository<Permission> _permissions;

    public OrgAccessService(
        IRepository<OrganizationMembership> memberships,
        IRepository<UserRole> userRoles,
        IRepository<Role> roles,
        IRepository<RolePermission> rolePermissions,
        IRepository<Permission> permissions)
    {
        _memberships = memberships;
        _userRoles = userRoles;
        _roles = roles;
        _rolePermissions = rolePermissions;
        _permissions = permissions;
    }

    public async Task<OrganizationMembership?> GetActiveMembershipAsync(Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        return await _memberships.FirstOrDefaultUnfilteredAsync(
            m => m.UserId == userId && m.OrganizationId == organizationId && m.Status == "Active", ct);
    }

    public async Task<IReadOnlyList<string>> GetRoleNamesAsync(Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var assignments = await _userRoles.ListUnfilteredAsync(
            ur => ur.UserId == userId && ur.OrganizationId == organizationId,
            page: 1, pageSize: 100, cancellationToken: ct);
        if (assignments.Items.Count == 0)
        {
            return Array.Empty<string>();
        }

        var roleIds = assignments.Items.Select(ur => ur.RoleId).ToHashSet();
        var roles = await _roles.ListUnfilteredAsync(
            r => roleIds.Contains(r.Id) && r.OrganizationId == organizationId,
            page: 1, pageSize: 100, cancellationToken: ct);
        return roles.Items.Select(r => r.Name).ToList();
    }

    public async Task<IReadOnlyList<string>> GetPermissionsAsync(Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var roleNames = await GetRoleNamesAsync(userId, organizationId, ct);
        if (roleNames.Contains(RoleNames.Owner))
        {
            return new[] { PermissionCatalog.All };
        }

        var assignments = await _userRoles.ListUnfilteredAsync(
            ur => ur.UserId == userId && ur.OrganizationId == organizationId,
            page: 1, pageSize: 100, cancellationToken: ct);
        var roleIds = assignments.Items.Select(ur => ur.RoleId).ToHashSet();
        if (roleIds.Count == 0)
        {
            return Array.Empty<string>();
        }

        var grants = await _rolePermissions.ListUnfilteredAsync(
            rp => roleIds.Contains(rp.RoleId),
            page: 1, pageSize: 500, cancellationToken: ct);
        var permissionIds = grants.Items.Select(g => g.PermissionId).ToHashSet();
        if (permissionIds.Count == 0)
        {
            return Array.Empty<string>();
        }

        var permissions = await _permissions.ListUnfilteredAsync(
            p => permissionIds.Contains(p.Id),
            page: 1, pageSize: 500, cancellationToken: ct);
        return permissions.Items.Select(p => p.Code).Distinct().ToList();
    }

    public async Task<Guid?> GetDefaultOrganizationIdAsync(Guid userId, CancellationToken ct = default)
    {
        // Most recently joined active membership wins.
        var memberships = await _memberships.ListUnfilteredAsync(
            m => m.UserId == userId && m.Status == "Active",
            page: 1, pageSize: 100,
            orderBy: q => q.OrderByDescending(m => m.JoinedAt ?? m.CreatedAt),
            cancellationToken: ct);
        return memberships.Items.Count == 0 ? null : memberships.Items[0].OrganizationId;
    }
}
