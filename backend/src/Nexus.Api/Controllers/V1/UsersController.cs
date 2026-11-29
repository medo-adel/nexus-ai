using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Organizations.Users.Commands;
using Nexus.Application.Organizations.Users.Queries;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>Organization users (docs/api/01-rest-api-contracts.md §5.6–5.11).</summary>
[Route("api/v1/organizations/{organizationId:guid}/users")]
public sealed class UsersController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public UsersController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    public sealed record InviteRequest(string Email, string FullName, string Role, string? Language);
    public sealed record UpdateUserRequest(string? FullName, string? Language, string? Role);
    public sealed record AssignRoleRequest(string Role);

    /// <summary>GET .../users (§5.6). List envelope; filter role:Member; search fullName/email.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.UsersRead)]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct)
    {
        var pagination = PaginationFromQuery();
        var result = await _mediator.Send(new ListUsersQuery(
            organizationId, pagination, FilterValue(pagination.Filter, "role")), ct);
        return FromResult(result);
    }

    /// <summary>POST .../users/invite (§5.7). Idempotency-Key: yes. Response 202.</summary>
    [HttpPost("invite")]
    [Authorize(Policy = PermissionCatalog.UsersInvite)]
    public async Task<IActionResult> Invite(
        Guid organizationId, [FromBody] InviteRequest request, CancellationToken ct)
    {
        if (_tenant.UserId is null)
        {
            return ErrorResult("unauthorized", "Authentication required.");
        }

        var result = await _mediator.Send(new InviteUserCommand(
            organizationId, request.Email, request.FullName, request.Role, request.Language,
            _tenant.UserId.Value, IdempotencyKey(), ClientIp()), ct);
        return FromResult(result, invitation => StatusCode(StatusCodes.Status202Accepted, invitation));
    }

    /// <summary>GET .../users/{userId} (§5.8). Viewer may read only their own record (handler-enforced).</summary>
    [HttpGet("{userId:guid}")]
    [Authorize]
    public async Task<IActionResult> Get(Guid organizationId, Guid userId, CancellationToken ct)
    {
        if (_tenant.UserId is null)
        {
            return ErrorResult("unauthorized", "Authentication required.");
        }

        var result = await _mediator.Send(new GetUserQuery(organizationId, userId, _tenant.UserId.Value), ct);
        return FromResult(result);
    }

    /// <summary>PATCH .../users/{userId} (§5.9). Permission rules are handler-enforced (self vs admin).</summary>
    [HttpPatch("{userId:guid}")]
    [Authorize]
    public async Task<IActionResult> Update(
        Guid organizationId, Guid userId, [FromBody] UpdateUserRequest request, CancellationToken ct)
    {
        if (_tenant.UserId is null)
        {
            return ErrorResult("unauthorized", "Authentication required.");
        }

        var result = await _mediator.Send(new UpdateUserCommand(
            organizationId, userId, _tenant.UserId.Value,
            request.FullName, request.Language, request.Role), ct);
        return FromResult(result);
    }

    /// <summary>DELETE .../users/{userId} (§5.10).</summary>
    [HttpDelete("{userId:guid}")]
    [Authorize(Policy = PermissionCatalog.UsersDelete)]
    public async Task<IActionResult> Delete(Guid organizationId, Guid userId, CancellationToken ct)
    {
        if (_tenant.UserId is null)
        {
            return ErrorResult("unauthorized", "Authentication required.");
        }

        var result = await _mediator.Send(new DeleteUserCommand(organizationId, userId, _tenant.UserId.Value), ct);
        return FromResult(result);
    }

    /// <summary>POST .../users/{userId}/roles (§5.11).</summary>
    [HttpPost("{userId:guid}/roles")]
    [Authorize(Policy = PermissionCatalog.RolesAssign)]
    public async Task<IActionResult> AssignRole(
        Guid organizationId, Guid userId, [FromBody] AssignRoleRequest request, CancellationToken ct)
    {
        if (_tenant.UserId is null)
        {
            return ErrorResult("unauthorized", "Authentication required.");
        }

        var result = await _mediator.Send(new AssignRoleCommand(
            organizationId, userId, _tenant.UserId.Value, request.Role), ct);
        return FromResult(result);
    }
}
