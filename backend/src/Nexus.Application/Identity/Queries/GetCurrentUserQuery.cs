using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Common.Services;
using Nexus.Application.Identity.DTOs;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Identity.Queries;

/// <summary>GET /api/v1/auth/me (§4.8): the user object from the token's org context.</summary>
public sealed record GetCurrentUserQuery : IRequest<Result<UserDto>>;

public sealed class GetCurrentUserQueryHandler : IRequestHandler<GetCurrentUserQuery, Result<UserDto>>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<Organization> _organizations;
    private readonly IOrgAccessService _access;
    private readonly ICurrentTenant _tenant;

    public GetCurrentUserQueryHandler(
        IRepository<User> users,
        IRepository<Organization> organizations,
        IOrgAccessService access,
        ICurrentTenant tenant)
    {
        _users = users;
        _organizations = organizations;
        _access = access;
        _tenant = tenant;
    }

    public async Task<Result<UserDto>> Handle(GetCurrentUserQuery request, CancellationToken ct)
    {
        if (_tenant.UserId is null || _tenant.OrganizationId is null)
        {
            return Result<UserDto>.Unauthorized("Authentication required.");
        }

        var user = await _users.GetByIdAsync(_tenant.UserId.Value, ct);
        if (user is null)
        {
            return Result<UserDto>.NotFound("User not found.");
        }

        var organization = await _organizations.GetByIdAsync(_tenant.OrganizationId.Value, ct);
        if (organization is null)
        {
            return Result<UserDto>.NotFound("Organization not found.");
        }

        var roles = await _access.GetRoleNamesAsync(user.Id, organization.Id, ct);
        var language = user.PreferredLanguage ?? organization.DefaultLanguage ?? "ar";
        return Result<UserDto>.Success(new UserDto(
            user.Id, user.Email, user.FullName, organization.Id,
            roles.Count > 0 ? roles[0] : "Member", language, user.CreatedAt));
    }
}
