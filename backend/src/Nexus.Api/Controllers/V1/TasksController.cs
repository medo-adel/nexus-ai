using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Api.Controllers.V1;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Tasks.Commands;
using Nexus.Application.Tasks.DTOs;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>Tasks (docs/api/01-rest-api-contracts.md §12).</summary>
[Route("api/v1/organizations/{organizationId:guid}/tasks")]
public sealed class TasksController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public TasksController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    /// <summary>GET .../tasks (§12.2). List envelope; filter status:/assigneeId:/priority:.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.TasksRead)]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct)
    {
        var pagination = PaginationFromQuery();
        var assignee = FilterValue(pagination.Filter, "assigneeId");
        var result = await _mediator.Send(new ListTasksQuery(
            organizationId, pagination,
            FilterValue(pagination.Filter, "status"),
            Guid.TryParse(assignee, out var assigneeId) ? assigneeId : null,
            FilterValue(pagination.Filter, "priority")), ct);
        return FromResult(result);
    }

    /// <summary>POST .../tasks (§12.3). Idempotency-Key: yes. Response 201. createdBy is server-side.</summary>
    [HttpPost]
    [Authorize(Policy = PermissionCatalog.TasksCreate)]
    public async Task<IActionResult> Create(
        Guid organizationId, [FromBody] TaskCreateRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new CreateTaskCommand(
            organizationId,
            new TaskCreateModel(
                request.Title, request.Description, request.Priority,
                request.AssigneeId, request.WorkflowId, request.DueAt),
            IdempotencyKey(), _tenant.UserId), ct);
        return FromResult(result, task => StatusCode(StatusCodes.Status201Created, task));
    }

    /// <summary>GET .../tasks/{taskId} (§12.4).</summary>
    [HttpGet("{taskId:guid}")]
    [Authorize(Policy = PermissionCatalog.TasksRead)]
    public async Task<IActionResult> Get(Guid organizationId, Guid taskId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetTaskQuery(organizationId, taskId), ct);
        return FromResult(result);
    }

    /// <summary>PATCH .../tasks/{taskId} (§12.5). Re-open is completed → open only.</summary>
    [HttpPatch("{taskId:guid}")]
    [Authorize(Policy = PermissionCatalog.TasksUpdate)]
    public async Task<IActionResult> Patch(
        Guid organizationId, Guid taskId, [FromBody] TaskPatchRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new PatchTaskCommand(
            organizationId, taskId,
            new TaskPatchModel(request.Title, request.Description, request.Status, request.Priority, request.DueAt),
            _tenant.UserId), ct);
        return FromResult(result);
    }

    /// <summary>DELETE .../tasks/{taskId} (§12.6). Response 204.</summary>
    [HttpDelete("{taskId:guid}")]
    [Authorize(Policy = PermissionCatalog.TasksDelete)]
    public async Task<IActionResult> Delete(Guid organizationId, Guid taskId, CancellationToken ct)
    {
        var result = await _mediator.Send(new DeleteTaskCommand(organizationId, taskId), ct);
        return FromResult(result, () => NoContent());
    }

    /// <summary>POST .../tasks/{taskId}/assign (§12.7). 404 when the assignee is not a member.</summary>
    [HttpPost("{taskId:guid}/assign")]
    [Authorize(Policy = PermissionCatalog.TasksAssign)]
    public async Task<IActionResult> Assign(
        Guid organizationId, Guid taskId, [FromBody] TaskAssignRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new AssignTaskCommand(
            organizationId, taskId, request.AssigneeId, _tenant.UserId), ct);
        return FromResult(result);
    }
}

/// <summary>POST task request body (§12.1 without id/org/timestamps/completedAt).</summary>
public sealed record TaskCreateRequest(
    string Title,
    string? Description,
    string? Priority,
    Guid? AssigneeId,
    Guid? WorkflowId,
    DateTime? DueAt);

/// <summary>PATCH task request body (§12.5). All fields optional.</summary>
public sealed record TaskPatchRequest(
    string? Title,
    string? Description,
    string? Status,
    string? Priority,
    DateTime? DueAt);

/// <summary>Assign request body (§12.7).</summary>
public sealed record TaskAssignRequest(Guid AssigneeId);
