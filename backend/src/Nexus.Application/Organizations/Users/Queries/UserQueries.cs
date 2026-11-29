using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Identity.DTOs;
using Nexus.Domain.Authorization;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Organizations.Users.Queries;

/// <summary>
/// GET /api/v1/organizations/{organizationId}/users (§5.6). List envelope
/// (§3.7); filter role:Member, search matches fullName/email, default sort
/// createdAt:asc. NOTE (Phase 3): the membership→user→role join is done in
/// memory after tenant-filtered loads — fine for early org sizes; move to a
/// server-side join if an org grows past a few hundred members.
/// </summary>
public sealed record ListUsersQuery(
    Guid OrganizationId,
    PaginationRequest Pagination,
    string? RoleFilter = null)
    : IRequest<Result<PagedResult<UserDto>>>;

public sealed class ListUsersQueryHandler : IRequestHandler<ListUsersQuery, Result<PagedResult<UserDto>>>
{
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IRepository<User> _users;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IRepository<Role> _roles;
    private readonly IRepository<Organization> _organizations;

    public ListUsersQueryHandler(
        IRepository<OrganizationMembership> memberships,
        IRepository<User> users,
        IRepository<UserRole> userRoles,
        IRepository<Role> roles,
        IRepository<Organization> organizations)
    {
        _memberships = memberships;
        _users = users;
        _userRoles = userRoles;
        _roles = roles;
        _organizations = organizations;
    }

    public async Task<Result<PagedResult<UserDto>>> Handle(ListUsersQuery request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<PagedResult<UserDto>>.NotFound("Organization not found.");
        }

        var memberships = await _memberships.ListAsync(
            m => m.OrganizationId == request.OrganizationId && m.Status != "Removed",
            1, 1000, cancellationToken: ct);
        var userIds = memberships.Items.Select(m => m.UserId).ToHashSet();
        if (userIds.Count == 0)
        {
            return Result<PagedResult<UserDto>>.Success(
                PagedResult<UserDto>.Empty(request.Pagination.SafePage, request.Pagination.SafePageSize));
        }

        var users = await _users.ListAsync(u => userIds.Contains(u.Id), 1, 1000, cancellationToken: ct);
        var assignments = await _userRoles.ListAsync(
            ur => ur.OrganizationId == request.OrganizationId && userIds.Contains(ur.UserId),
            1, 1000, cancellationToken: ct);
        var roleIds = assignments.Items.Select(ur => ur.RoleId).ToHashSet();
        var roles = await _roles.ListAsync(r => roleIds.Contains(r.Id), 1, 100, cancellationToken: ct);
        var roleNameById = roles.Items.ToDictionary(r => r.Id, r => r.Name);
        var roleByUser = assignments.Items
            .GroupBy(ur => ur.UserId)
            .ToDictionary(
                g => g.Key,
                g => roleNameById.TryGetValue(g.First().RoleId, out var name) ? name : "Member");

        var search = request.Pagination.Search?.Trim().ToLowerInvariant();
        var query = users.Items.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(u =>
                u.FullName.ToLowerInvariant().Contains(search) ||
                u.Email.ToLowerInvariant().Contains(search));
        }

        if (!string.IsNullOrWhiteSpace(request.RoleFilter))
        {
            var wanted = request.RoleFilter.Trim();
            query = query.Where(u =>
                roleByUser.TryGetValue(u.Id, out var rn) && string.Equals(rn, wanted, StringComparison.OrdinalIgnoreCase));
        }

        var sorted = request.Pagination.Sort?.Trim().ToLowerInvariant() switch
        {
            "createdat:desc" => query.OrderByDescending(u => u.CreatedAt),
            "email:asc" => query.OrderBy(u => u.Email),
            "email:desc" => query.OrderByDescending(u => u.Email),
            _ => query.OrderBy(u => u.CreatedAt),
        };

        var all = sorted.ToList();
        var page = request.Pagination.SafePage;
        var pageSize = request.Pagination.SafePageSize;
        var items = all
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(u => new UserDto(
                u.Id, u.Email, u.FullName, request.OrganizationId,
                roleByUser.TryGetValue(u.Id, out var rn) ? rn : "Member",
                u.PreferredLanguage ?? organization.DefaultLanguage ?? "ar",
                u.CreatedAt))
            .ToList();

        return Result<PagedResult<UserDto>>.Success(new PagedResult<UserDto>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalItems = all.Count,
        });
    }
}

/// <summary>
/// GET /api/v1/organizations/{organizationId}/users/{userId} (§5.8).
/// A Member may read their own record; reading another user's record requires
/// users.read. Viewer does not hold users.read, so a Viewer may read only
/// their own record — enforced server-side.
/// </summary>
public sealed record GetUserQuery(Guid OrganizationId, Guid UserId, Guid ActorUserId)
    : IRequest<Result<UserDto>>;

public sealed class GetUserQueryHandler : IRequestHandler<GetUserQuery, Result<UserDto>>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<Organization> _organizations;
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IRepository<Role> _roles;
    private readonly ICurrentTenant _tenant;

    public GetUserQueryHandler(
        IRepository<User> users,
        IRepository<Organization> organizations,
        IRepository<OrganizationMembership> memberships,
        IRepository<UserRole> userRoles,
        IRepository<Role> roles,
        ICurrentTenant tenant)
    {
        _users = users;
        _organizations = organizations;
        _memberships = memberships;
        _userRoles = userRoles;
        _roles = roles;
        _tenant = tenant;
    }

    public async Task<Result<UserDto>> Handle(GetUserQuery request, CancellationToken ct)
    {
        var isSelf = request.ActorUserId == request.UserId;
        if (!isSelf && !_tenant.HasPermission(PermissionCatalog.UsersRead))
        {
            return Result<UserDto>.Forbidden("You do not have permission to read other users.");
        }

        var membership = await _memberships.FirstOrDefaultAsync(
            m => m.OrganizationId == request.OrganizationId && m.UserId == request.UserId, ct);
        if (membership is null)
        {
            return Result<UserDto>.NotFound("User not found in this organization.");
        }

        var user = await _users.GetByIdAsync(request.UserId, ct);
        if (user is null)
        {
            return Result<UserDto>.NotFound("User not found.");
        }

        var assignments = await _userRoles.ListAsync(
            ur => ur.OrganizationId == request.OrganizationId && ur.UserId == user.Id,
            1, 100, cancellationToken: ct);
        var roleIds = assignments.Items.Select(ur => ur.RoleId).ToHashSet();
        var roles = await _roles.ListAsync(r => roleIds.Contains(r.Id), 1, 100, cancellationToken: ct);
        var roleName = roles.Items.Count > 0 ? roles.Items[0].Name : "Member";

        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        var language = user.PreferredLanguage ?? organization?.DefaultLanguage ?? "ar";
        return Result<UserDto>.Success(new UserDto(
            user.Id, user.Email, user.FullName, request.OrganizationId, roleName, language, user.CreatedAt));
    }
}
