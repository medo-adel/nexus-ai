using MediatR;
using Nexus.Application.Authorization.DTOs;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Domain.Authorization;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Authorization.Queries;

/// <summary>
/// GET /api/v1/organizations/{organizationId}/roles (§5.12).
/// The four roles are fixed in v1. Custom roles are not offered.
/// </summary>
public sealed record ListRolesQuery(Guid OrganizationId) : IRequest<Result<IReadOnlyList<RoleDto>>>;

public sealed class ListRolesQueryHandler : IRequestHandler<ListRolesQuery, Result<IReadOnlyList<RoleDto>>>
{
    private readonly IRepository<Role> _roles;
    private readonly IRepository<RolePermission> _rolePermissions;
    private readonly IRepository<Permission> _permissions;
    private readonly IRepository<Organization> _organizations;

    public ListRolesQueryHandler(
        IRepository<Role> roles,
        IRepository<RolePermission> rolePermissions,
        IRepository<Permission> permissions,
        IRepository<Organization> organizations)
    {
        _roles = roles;
        _rolePermissions = rolePermissions;
        _permissions = permissions;
        _organizations = organizations;
    }

    public async Task<Result<IReadOnlyList<RoleDto>>> Handle(ListRolesQuery request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<IReadOnlyList<RoleDto>>.NotFound("Organization not found.");
        }

        var roles = await _roles.ListAsync(
            r => r.OrganizationId == request.OrganizationId,
            1, 100, orderBy: q => q.OrderBy(r => r.Name), cancellationToken: ct);

        var result = new List<RoleDto>();
        foreach (var role in roles.Items)
        {
            if (role.Name == RoleNames.Owner)
            {
                result.Add(new RoleDto(role.Name, role.Description, role.IsSystem, new[] { PermissionCatalog.All }));
                continue;
            }

            var grants = await _rolePermissions.ListAsync(
                rp => rp.RoleId == role.Id, 1, 500, cancellationToken: ct);
            var permissionIds = grants.Items.Select(g => g.PermissionId).ToHashSet();
            var permissions = permissionIds.Count == 0
                ? Array.Empty<Permission>()
                : (await _permissions.ListAsync(p => permissionIds.Contains(p.Id), 1, 500, cancellationToken: ct)).Items;
            result.Add(new RoleDto(
                role.Name, role.Description, role.IsSystem,
                permissions.Select(p => p.Code).OrderBy(c => c).ToList()));
        }

        return Result<IReadOnlyList<RoleDto>>.Success(result);
    }
}
