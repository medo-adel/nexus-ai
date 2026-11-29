using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Api.Controllers.V1;
using Nexus.Application.Agents.Commands;
using Nexus.Application.Agents.DTOs;
using Nexus.Application.Agents.Queries;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>Agents (docs/api/01-rest-api-contracts.md §6).</summary>
[Route("api/v1/organizations/{organizationId:guid}/agents")]
public sealed class AgentsController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public AgentsController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    /// <summary>GET .../agents (§6.2). List envelope; filter agentType:/status:; search name.</summary>
    [HttpGet]
    [Authorize(Policy = PermissionCatalog.AgentsRead)]
    public async Task<IActionResult> List(Guid organizationId, CancellationToken ct)
    {
        var pagination = PaginationFromQuery();
        var result = await _mediator.Send(new ListAgentsQuery(
            organizationId, pagination,
            FilterValue(pagination.Filter, "agentType"),
            FilterValue(pagination.Filter, "status")), ct);
        return FromResult(result);
    }

    /// <summary>GET .../agents/types (§6.9). The nine fixed agent types.</summary>
    [HttpGet("types")]
    [Authorize(Policy = PermissionCatalog.AgentsRead)]
    public async Task<IActionResult> Types(Guid organizationId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAgentTypesQuery(), ct);
        return FromResult(result, types => Ok(new { agentTypes = types }));
    }

    /// <summary>GET .../agents/{agentId} (§6.4).</summary>
    [HttpGet("{agentId:guid}")]
    [Authorize(Policy = PermissionCatalog.AgentsRead)]
    public async Task<IActionResult> Get(Guid organizationId, Guid agentId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAgentQuery(organizationId, agentId), ct);
        return FromResult(result);
    }

    /// <summary>POST .../agents (§6.3). Idempotency-Key: yes. Response 201.</summary>
    [HttpPost]
    [Authorize(Policy = PermissionCatalog.AgentsCreate)]
    public async Task<IActionResult> Create(
        Guid organizationId, [FromBody] AgentCreateRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new CreateAgentCommand(
            organizationId,
            new AgentUpsertModel(
                request.AgentType, request.Name, request.Description, request.Status,
                request.Llm, request.Tools, request.Memory, request.Limits, request.StructuredOutput),
            IdempotencyKey(),
            _tenant.UserId), ct);
        return FromResult(result, agent => StatusCode(StatusCodes.Status201Created, agent));
    }

    /// <summary>PUT .../agents/{agentId} (§6.5). Full replacement; agentType cannot change (422).</summary>
    [HttpPut("{agentId:guid}")]
    [Authorize(Policy = PermissionCatalog.AgentsUpdate)]
    public async Task<IActionResult> Update(
        Guid organizationId, Guid agentId, [FromBody] AgentCreateRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new UpdateAgentCommand(
            organizationId, agentId,
            new AgentUpsertModel(
                request.AgentType, request.Name, request.Description, request.Status,
                request.Llm, request.Tools, request.Memory, request.Limits, request.StructuredOutput),
            _tenant.UserId), ct);
        return FromResult(result);
    }

    /// <summary>PATCH .../agents/{agentId} (§6.6). Partial update / configure.</summary>
    [HttpPatch("{agentId:guid}")]
    [Authorize(Policy = PermissionCatalog.AgentsConfigure)]
    public async Task<IActionResult> Patch(
        Guid organizationId, Guid agentId, [FromBody] AgentPatchRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new PatchAgentCommand(
            organizationId, agentId,
            new AgentPatchModel(
                request.Status, request.Llm?.Model, request.Llm?.Temperature, request.Llm?.MaxTokens,
                request.Tools, request.Memory, request.Limits, request.StructuredOutput),
            _tenant.UserId), ct);
        return FromResult(result);
    }

    /// <summary>DELETE .../agents/{agentId} (§6.7). Response 204; 409 when a running execution references it.</summary>
    [HttpDelete("{agentId:guid}")]
    [Authorize(Policy = PermissionCatalog.AgentsDelete)]
    public async Task<IActionResult> Delete(Guid organizationId, Guid agentId, CancellationToken ct)
    {
        var result = await _mediator.Send(new DeleteAgentCommand(organizationId, agentId, _tenant.UserId), ct);
        return FromResult(result, () => NoContent());
    }

    /// <summary>GET .../agents/{agentId}/executions (§6.8). Agent execution history.</summary>
    [HttpGet("{agentId:guid}/executions")]
    [Authorize(Policy = PermissionCatalog.ExecutionsRead)]
    public async Task<IActionResult> AgentExecutions(Guid organizationId, Guid agentId, CancellationToken ct)
    {
        var pagination = PaginationFromQuery();
        var result = await _mediator.Send(new ListAgentExecutionsQuery(
            organizationId, agentId, pagination, FilterValue(pagination.Filter, "status")), ct);
        return FromResult(result);
    }
}

/// <summary>POST/PUT agent request body (§6.1 without id/org/timestamps).</summary>
public sealed record AgentCreateRequest(
    string AgentType,
    string Name,
    string? Description,
    string Status,
    AgentLlmDto Llm,
    IReadOnlyList<AgentToolDto> Tools,
    AgentMemoryDto Memory,
    AgentLimitsDto Limits,
    AgentStructuredOutputDto StructuredOutput);

/// <summary>PATCH agent request body (§6.6). All fields optional.</summary>
public sealed record AgentPatchRequest(
    string? Status,
    AgentLlmPatch? Llm,
    IReadOnlyList<AgentToolDto>? Tools,
    AgentMemoryDto? Memory,
    AgentLimitsDto? Limits,
    AgentStructuredOutputDto? StructuredOutput);

public sealed record AgentLlmPatch(string? Model, decimal? Temperature, int? MaxTokens);
