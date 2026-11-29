using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Approvals.Commands;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>Approvals (docs/api/01-rest-api-contracts.md §13). Single approver (Owner/Admin), 24h expiry, no bypass.</summary>
[Route("api/v1/organizations/{organizationId:guid}/approvals")]
public sealed class ApprovalsController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public ApprovalsController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    /// <summary>GET .../approvals (§13.3). filter status:/executionId:. Members see only their own executions' approvals.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.ApprovalsRead)]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct)
    {
        var pagination = PaginationFromQuery();
        Guid.TryParse(FilterValue(pagination.Filter, "executionId"), out var executionId);
        var result = await _mediator.Send(new ListApprovalsQuery(
            organizationId, pagination,
            FilterValue(pagination.Filter, "status"),
            executionId == Guid.Empty ? null : executionId,
            _tenant.UserId,
            _tenant.Roles), ct);
        return FromResult(result);
    }

    /// <summary>GET .../approvals/{approvalId} (§13.4).</summary>
    [HttpGet("{approvalId:guid}")]
    [Authorize(Policy = PermissionCatalog.ApprovalsRead)]
    public async Task<IActionResult> Get(Guid organizationId, Guid approvalId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetApprovalQuery(organizationId, approvalId), ct);
        return FromResult(result);
    }

    /// <summary>
    /// POST .../approvals/{approvalId}/decide (§13.5). Owner/Admin only.
    /// Idempotency-Key: yes. 409 when already decided, 410 when expired.
    /// </summary>
    [HttpPost("{approvalId:guid}/decide")]
    [Authorize(Policy = PermissionCatalog.ApprovalsDecide)]
    public async Task<IActionResult> Decide(
        Guid organizationId, Guid approvalId, [FromBody] ApprovalDecideRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new DecideApprovalCommand(
            organizationId, approvalId, request.Decision, request.Comment,
            IdempotencyKey(), _tenant.UserId, _tenant.Roles), ct);
        return FromResult(result);
    }

    /// <summary>GET .../approvals/{approvalId}/audit (§13.6). Per-approval audit trail.</summary>
    [HttpGet("{approvalId:guid}/audit")]
    [Authorize(Policy = PermissionCatalog.ApprovalsRead)]
    public async Task<IActionResult> Audit(Guid organizationId, Guid approvalId, CancellationToken ct)
    {
        var pagination = PaginationFromQuery();
        var result = await _mediator.Send(new GetApprovalAuditQuery(organizationId, approvalId, pagination), ct);
        return FromResult(result);
    }
}

/// <summary>POST .../approvals/{id}/decide request body (§13.5).</summary>
public sealed record ApprovalDecideRequest(string Decision, string? Comment);
