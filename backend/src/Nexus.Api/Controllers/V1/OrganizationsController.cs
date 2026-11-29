using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Organizations.Commands;
using Nexus.Application.Organizations.Queries;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>Organizations (docs/api/01-rest-api-contracts.md §5).</summary>
[Route("api/v1/organizations")]
public sealed class OrganizationsController : ApiControllerBase
{
    private readonly IMediator _mediator;

    public OrganizationsController(IMediator mediator)
    {
        _mediator = mediator;
    }

    public sealed record OwnerRequest(string Email, string FullName, string Password, string? Language);
    public sealed record CreateOrganizationRequest(string Name, string? DefaultLanguage, OwnerRequest Owner);
    public sealed record UpdateOrganizationRequest(string Name, string DefaultLanguage);
    public sealed record UpdateSettingsRequest(string? DefaultLanguage, string? DefaultAgentModel);

    /// <summary>POST /api/v1/organizations (§5.1). Sign-up: creates the org + first Owner. Idempotency-Key: yes.</summary>
    [HttpPost]
    [AllowAnonymous]
    public async Task<IActionResult> Create([FromBody] CreateOrganizationRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new CreateOrganizationCommand(
            request.Name,
            request.DefaultLanguage,
            request.Owner.Email,
            request.Owner.FullName,
            request.Owner.Password,
            request.Owner.Language,
            IdempotencyKey(),
            ClientIp()), ct);
        return FromResult(result, response => CreatedAtAction(
            nameof(Get),
            new { organizationId = response.Organization.Id },
            response));
    }

    /// <summary>GET /api/v1/organizations/{organizationId} (§5.2).</summary>
    [HttpGet("{organizationId:guid}")]
    [Authorize(Policy = PermissionCatalog.OrganizationsRead)]
    public async Task<IActionResult> Get(Guid organizationId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetOrganizationQuery(organizationId), ct);
        return FromResult(result);
    }

    /// <summary>PUT /api/v1/organizations/{organizationId} (§5.3).</summary>
    [HttpPut("{organizationId:guid}")]
    [Authorize(Policy = PermissionCatalog.OrganizationsUpdate)]
    public async Task<IActionResult> Update(
        Guid organizationId, [FromBody] UpdateOrganizationRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new UpdateOrganizationCommand(organizationId, request.Name, request.DefaultLanguage), ct);
        return FromResult(result);
    }

    /// <summary>PATCH /api/v1/organizations/{organizationId}/settings (§5.4).</summary>
    [HttpPatch("{organizationId:guid}/settings")]
    [Authorize(Policy = PermissionCatalog.OrganizationsSettingsUpdate)]
    public async Task<IActionResult> UpdateSettings(
        Guid organizationId, [FromBody] UpdateSettingsRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new UpdateOrganizationSettingsCommand(organizationId, request.DefaultLanguage, request.DefaultAgentModel), ct);
        return FromResult(result);
    }

    /// <summary>DELETE /api/v1/organizations/{organizationId} (§5.5, Owner only). Soft delete — see handler.</summary>
    [HttpDelete("{organizationId:guid}")]
    [Authorize(Policy = PermissionCatalog.OrganizationsDelete)]
    public async Task<IActionResult> Delete(Guid organizationId, CancellationToken ct)
    {
        var result = await _mediator.Send(new DeleteOrganizationCommand(organizationId), ct);
        return FromResult(result);
    }
}
