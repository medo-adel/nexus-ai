using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Api.Controllers.V1;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Workflows.Commands;
using Nexus.Application.Workflows.DTOs;
using Nexus.Domain.Authorization;
using Nexus.Domain.Workflows;

namespace Nexus.Api.Controllers.V1;

/// <summary>Workflow definitions (docs/api/01-rest-api-contracts.md §8) + execute (§9.3).</summary>
[Route("api/v1/organizations/{organizationId:guid}/workflows")]
public sealed class WorkflowsController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public WorkflowsController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    /// <summary>GET .../workflows (§8.2). List envelope; filter status:/mode:; search name. Latest version per family.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.WorkflowsRead)]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct)
    {
        var pagination = PaginationFromQuery();
        var result = await _mediator.Send(new ListWorkflowDefinitionsQuery(
            organizationId, pagination,
            FilterValue(pagination.Filter, "status"),
            FilterValue(pagination.Filter, "mode")), ct);
        return FromResult(result);
    }

    /// <summary>POST .../workflows (§8.3). Idempotency-Key: yes. Response 201, version 1.</summary>
    [HttpPost]
    [Authorize(Policy = PermissionCatalog.WorkflowsCreate)]
    public async Task<IActionResult> Create(
        Guid organizationId, [FromBody] WorkflowDefinitionRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new CreateWorkflowDefinitionCommand(
            organizationId, request.ToUpsert(), IdempotencyKey(), _tenant.UserId), ct);
        return FromResult(result, workflow => StatusCode(StatusCodes.Status201Created, workflow));
    }

    /// <summary>GET .../workflows/{workflowId} (§8.4). ?version=N returns that version; default is latest.</summary>
    [HttpGet("{workflowId:guid}")]
    [Authorize(Policy = PermissionCatalog.WorkflowsRead)]
    public async Task<IActionResult> Get(Guid organizationId, Guid workflowId, [FromQuery] int? version, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetWorkflowDefinitionQuery(organizationId, workflowId, version), ct);
        return FromResult(result);
    }

    /// <summary>PUT .../workflows/{workflowId} (§8.5). Full replacement; creates a new version. 409 when archived.</summary>
    [HttpPut("{workflowId:guid}")]
    [Authorize(Policy = PermissionCatalog.WorkflowsUpdate)]
    public async Task<IActionResult> Update(
        Guid organizationId, Guid workflowId, [FromBody] WorkflowDefinitionRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new UpdateWorkflowDefinitionCommand(
            organizationId, workflowId, request.ToUpsert(), _tenant.UserId), ct);
        return FromResult(result);
    }

    /// <summary>PATCH .../workflows/{workflowId} (§8.6). name/description/status only.</summary>
    [HttpPatch("{workflowId:guid}")]
    [Authorize(Policy = PermissionCatalog.WorkflowsUpdate)]
    public async Task<IActionResult> Patch(
        Guid organizationId, Guid workflowId, [FromBody] WorkflowDefinitionPatchRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new PatchWorkflowDefinitionCommand(
            organizationId, workflowId,
            new WorkflowDefinitionPatchModel(request.Name, request.Description, request.Status),
            _tenant.UserId), ct);
        return FromResult(result);
    }

    /// <summary>DELETE .../workflows/{workflowId} (§8.7). Response 204; 409 when running executions exist.</summary>
    [HttpDelete("{workflowId:guid}")]
    [Authorize(Policy = PermissionCatalog.WorkflowsDelete)]
    public async Task<IActionResult> Delete(Guid organizationId, Guid workflowId, CancellationToken ct)
    {
        var result = await _mediator.Send(new DeleteWorkflowDefinitionCommand(organizationId, workflowId), ct);
        return FromResult(result, () => NoContent());
    }

    /// <summary>POST .../workflows/{workflowId}/execute (§9.3). Idempotency-Key: yes. Response 202.</summary>
    [HttpPost("{workflowId:guid}/execute")]
    [Authorize(Policy = PermissionCatalog.WorkflowsExecute)]
    public async Task<IActionResult> Execute(
        Guid organizationId, Guid workflowId, [FromBody] WorkflowExecuteRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new ExecuteWorkflowCommand(
            organizationId, workflowId,
            new WorkflowExecuteModel(request.Input, request.Priority),
            IdempotencyKey(), _tenant.UserId), ct);
        return FromResult(result, execution => StatusCode(StatusCodes.Status202Accepted, execution));
    }
}

/// <summary>POST/PUT workflow request body (§8.1 without id/org/version/timestamps).</summary>
public sealed record WorkflowDefinitionRequest(
    string Name,
    string? Description,
    string Status,
    string Mode,
    IReadOnlyList<WorkflowStepRequest> Steps,
    WorkflowLimitsRequest? Limits,
    string OnApprovalExpired,
    bool RequiresApproval)
{
    public WorkflowDefinitionUpsertModel ToUpsert() => new(
        Name,
        Description,
        Status,
        Mode,
        Steps.Select(s => s.ToModel()).ToList(),
        Limits?.MaxExecutionTimeSeconds ?? 3600,
        Limits?.MaxIterations ?? 50,
        OnApprovalExpired,
        RequiresApproval);
}

public sealed record WorkflowStepRequest(
    string Id,
    string Name,
    Guid? AgentId,
    string AgentType,
    IReadOnlyList<string> DependsOn,
    JsonElement? Input,
    bool RequiresApproval,
    bool RequiresTwoApprovals,
    string ApprovalKind,
    int? TimeoutSeconds,
    int MaxRetries,
    WorkflowStepConditionRequest? Condition)
{
    public WorkflowStepModel ToModel() => new(
        Id,
        Name,
        AgentId,
        AgentType,
        DependsOn,
        Input,
        RequiresApproval,
        RequiresTwoApprovals,
        ApprovalKind,
        TimeoutSeconds,
        MaxRetries,
        Condition is null ? null : new WorkflowStepConditionModel(Condition.Step, Condition.Field, Condition.EqualsValue));
}

public sealed record WorkflowStepConditionRequest(string Step, string Field, [property: JsonPropertyName("equals")] JsonElement EqualsValue);

public sealed record WorkflowLimitsRequest(int MaxExecutionTimeSeconds, int MaxIterations);

/// <summary>PATCH workflow request body (§8.6). All fields optional.</summary>
public sealed record WorkflowDefinitionPatchRequest(
    string? Name,
    string? Description,
    string? Status);

/// <summary>Execute request body (§9.3).</summary>
public sealed record WorkflowExecuteRequest(JsonElement? Input, string? Priority);
