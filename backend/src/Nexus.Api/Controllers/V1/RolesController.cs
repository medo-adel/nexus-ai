using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Authorization.Queries;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>Roles (docs/api/01-rest-api-contracts.md §5.12). The four roles are fixed in v1.</summary>
[Route("api/v1/organizations/{organizationId:guid}/roles")]
public sealed class RolesController : ApiControllerBase
{
    private readonly IMediator _mediator;

    public RolesController(IMediator mediator)
    {
        _mediator = mediator;
    }

    /// <summary>GET .../roles (§5.12). Response: { "roles": [...] }.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.RolesRead)]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct)
    {
        var result = await _mediator.Send(new ListRolesQuery(organizationId), ct);
        return FromResult(result, roles => Ok(new { roles }));
    }
}
