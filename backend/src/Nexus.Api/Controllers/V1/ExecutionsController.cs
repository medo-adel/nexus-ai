using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Executions.Commands;
using Nexus.Application.Executions.Queries;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>
/// Executions (docs/api/01-rest-api-contracts.md §9).
/// Phase 4: ad-hoc starts only (POST .../executions). The workflow-based
/// POST .../workflows/{id}/execute arrives with workflow definitions in Phase 6.
/// </summary>
[Route("api/v1/organizations/{organizationId:guid}/executions")]
public sealed class ExecutionsController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public ExecutionsController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    /// <summary>POST .../executions — ad-hoc start (202 queued). Idempotency-Key: yes.</summary>
    [HttpPost]
    [Authorize(Policy = PermissionCatalog.WorkflowsExecute)]
    public async Task<IActionResult> Start(
        Guid organizationId, [FromBody] ExecutionStartRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new StartAdhocExecutionCommand(
            organizationId, request.Task, request.Input, request.Language, request.Priority,
            IdempotencyKey(), _tenant.UserId), ct);
        return FromResult(result, accepted => StatusCode(StatusCodes.Status202Accepted, accepted));
    }

    /// <summary>GET .../executions (§9.4). List envelope; filter status:/workflowId:/userId:.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.ExecutionsRead)]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct)
    {
        var pagination = PaginationFromQuery();
        Guid.TryParse(FilterValue(pagination.Filter, "workflowId"), out var workflowId);
        Guid.TryParse(FilterValue(pagination.Filter, "userId"), out var userId);
        var result = await _mediator.Send(new ListExecutionsQuery(
            organizationId, pagination,
            FilterValue(pagination.Filter, "status"),
            workflowId == Guid.Empty ? null : workflowId,
            userId == Guid.Empty ? null : userId), ct);
        return FromResult(result);
    }

    /// <summary>GET .../executions/{executionId} (§9.5). Full execution object.</summary>
    [HttpGet("{executionId:guid}")]
    [Authorize(Policy = PermissionCatalog.ExecutionsRead)]
    public async Task<IActionResult> Get(Guid organizationId, Guid executionId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetExecutionQuery(organizationId, executionId), ct);
        return FromResult(result);
    }

    /// <summary>GET .../executions/{executionId}/steps/{stepId} (§9.10). Single step.</summary>
    [HttpGet("{executionId:guid}/steps/{stepId}")]
    [Authorize(Policy = PermissionCatalog.ExecutionsRead)]
    public async Task<IActionResult> GetStep(Guid organizationId, Guid executionId, string stepId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetExecutionStepQuery(organizationId, executionId, stepId), ct);
        return FromResult(result);
    }

    /// <summary>POST .../executions/{executionId}/pause (§9.6). 409 when terminal, already paused, or waiting_approval.</summary>
    [HttpPost("{executionId:guid}/pause")]
    [Authorize(Policy = PermissionCatalog.WorkflowsExecute)]
    public async Task<IActionResult> Pause(Guid organizationId, Guid executionId, CancellationToken ct)
    {
        var result = await _mediator.Send(new PauseExecutionCommand(organizationId, executionId, _tenant.UserId), ct);
        return FromResult(result);
    }

    /// <summary>POST .../executions/{executionId}/resume (§9.7). 409 when not paused.</summary>
    [HttpPost("{executionId:guid}/resume")]
    [Authorize(Policy = PermissionCatalog.WorkflowsExecute)]
    public async Task<IActionResult> Resume(Guid organizationId, Guid executionId, CancellationToken ct)
    {
        var result = await _mediator.Send(new ResumeExecutionCommand(organizationId, executionId, _tenant.UserId), ct);
        return FromResult(result);
    }

    /// <summary>
    /// POST .../executions/{executionId}/cancel (§9.8). Either
    /// workflows.cancel OR executions.cancel authorises this endpoint
    /// (the policy system holds one policy per endpoint, so the OR is
    /// checked in the handler below — a user with neither gets 403).
    /// </summary>
    [HttpPost("{executionId:guid}/cancel")]
    [Authorize]
    public async Task<IActionResult> Cancel(
        Guid organizationId, Guid executionId, [FromBody] ExecutionCancelRequest? request, CancellationToken ct)
    {
        if (!_tenant.HasPermission(PermissionCatalog.WorkflowsCancel)
            && !_tenant.HasPermission(PermissionCatalog.ExecutionsCancel))
        {
            return ErrorResult("forbidden", "You do not have permission to cancel executions.");
        }

        var result = await _mediator.Send(new CancelExecutionCommand(
            organizationId, executionId, request?.Reason, _tenant.UserId), ct);
        return FromResult(result);
    }

    /// <summary>POST .../executions/{executionId}/retry (§9.9). 202; only failed executions. Idempotency-Key: yes.</summary>
    [HttpPost("{executionId:guid}/retry")]
    [Authorize(Policy = PermissionCatalog.ExecutionsRetry)]
    public async Task<IActionResult> Retry(Guid organizationId, Guid executionId, CancellationToken ct)
    {
        var result = await _mediator.Send(new RetryExecutionCommand(
            organizationId, executionId, IdempotencyKey(), _tenant.UserId), ct);
        return FromResult(result, accepted => StatusCode(StatusCodes.Status202Accepted, accepted));
    }
}

/// <summary>POST .../executions request body (ad-hoc, Phase 4).</summary>
public sealed record ExecutionStartRequest(
    string Task,
    JsonElement? Input,
    string? Language,
    string? Priority);

/// <summary>POST .../executions/{id}/cancel request body (§9.8). Reason optional.</summary>
public sealed record ExecutionCancelRequest(string? Reason);
