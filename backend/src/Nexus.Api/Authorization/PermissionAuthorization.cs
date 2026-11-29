using Microsoft.AspNetCore.Authorization;
using Nexus.Application.Common.Interfaces;

namespace Nexus.Api.Authorization;

/// <summary>
/// Permission requirement: one requirement per permission string
/// (docs/api/01-rest-api-contracts.md §3.3). Policies are registered per
/// permission code in Program.cs; controllers use [Authorize(Policy = "users.read")].
/// </summary>
public sealed class PermissionRequirement : IAuthorizationRequirement
{
    public PermissionRequirement(string permission)
    {
        Permission = permission;
    }

    public string Permission { get; }
}

/// <summary>
/// Server-side permission check: the caller's JWT permissions (from
/// ICurrentTenant) must contain the required permission, or "*" (Owner).
/// Nothing here trusts the frontend.
/// </summary>
public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    private readonly ICurrentTenant _tenant;

    public PermissionAuthorizationHandler(ICurrentTenant tenant)
    {
        _tenant = tenant;
    }

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PermissionRequirement requirement)
    {
        if (_tenant.HasPermission(requirement.Permission))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
