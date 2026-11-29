using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Tools;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>Tools (docs/api/01-rest-api-contracts.md §7). Configuration + permission records only — never an execution API.</summary>
[Route("api/v1/organizations/{organizationId:guid}/tools")]
public sealed class ToolsController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public ToolsController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    /// <summary>GET .../tools (§7.2). The three tools, in order. Not paginated.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.ToolsRead)]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct)
    {
        var result = await _mediator.Send(new ListToolsQuery(organizationId), ct);
        return FromResult(result, tools => Ok(new { tools }));
    }

    /// <summary>PATCH .../tools/{tool} (§7.3). Org-level enable/disable + config.</summary>
    [HttpPatch("{tool}")]
    [Authorize(Policy = PermissionCatalog.ToolsConfigure)]
    public async Task<IActionResult> Configure(
        Guid organizationId, string tool, [FromBody] ToolConfigureRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new ConfigureToolCommand(
            organizationId, tool, request.Enabled, request.Config, _tenant.UserId), ct);
        return FromResult(result);
    }
}

/// <summary>PATCH .../tools/{tool} request body (§7.3).</summary>
public sealed record ToolConfigureRequest(
    bool? Enabled,
    IDictionary<string, object?>? Config);
