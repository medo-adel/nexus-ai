using MediatR;
using Nexus.Application.Agents.DTOs;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Executions.DTOs;
using Nexus.Domain.Agents;
using Nexus.Domain.Executions;

namespace Nexus.Application.Agents.Queries;

public sealed record ListAgentsQuery(
    Guid OrganizationId,
    PaginationRequest Pagination,
    string? AgentTypeFilter,
    string? StatusFilter)
    : IRequest<Result<PagedResult<AgentDto>>>;

public sealed record GetAgentQuery(Guid OrganizationId, Guid AgentId)
    : IRequest<Result<AgentDto>>;

public sealed record ListAgentExecutionsQuery(
    Guid OrganizationId,
    Guid AgentId,
    PaginationRequest Pagination,
    string? StatusFilter)
    : IRequest<Result<PagedResult<ExecutionDto>>>;

public sealed record GetAgentTypesQuery : IRequest<Result<IReadOnlyList<AgentTypeDto>>>;

public sealed class ListAgentsQueryHandler : IRequestHandler<ListAgentsQuery, Result<PagedResult<AgentDto>>>
{
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<AgentConfig> _configs;
    private readonly IRepository<ToolPermission> _toolPermissions;
    private readonly IRepository<Tool> _tools;

    public ListAgentsQueryHandler(
        IRepository<Agent> agents,
        IRepository<AgentConfig> configs,
        IRepository<ToolPermission> toolPermissions,
        IRepository<Tool> tools)
    {
        _agents = agents;
        _configs = configs;
        _toolPermissions = toolPermissions;
        _tools = tools;
    }

    public async Task<Result<PagedResult<AgentDto>>> Handle(ListAgentsQuery request, CancellationToken ct)
    {
        var type = AgentTypes.FromContractName(request.AgentTypeFilter);
        var page = await _agents.ListAsync(
            a => a.OrganizationId == request.OrganizationId
                && (type == null || a.AgentType == type)
                && (request.StatusFilter == null || a.Status.Equals(request.StatusFilter, StringComparison.OrdinalIgnoreCase))
                && (request.Pagination.Search == null || a.Name.Contains(request.Pagination.Search)),
            request.Pagination.SafePage,
            request.Pagination.SafePageSize,
            orderBy: q => q.OrderBy(a => a.CreatedAt),
            cancellationToken: ct);

        var tools = await _tools.ListAsync(null, 1, 50, cancellationToken: ct);
        var dtos = new List<AgentDto>();
        foreach (var agent in page.Items)
        {
            var config = agent.CurrentConfigId is null
                ? null
                : await _configs.GetByIdAsync(agent.CurrentConfigId.Value, ct);
            var permissions = await _toolPermissions.ListAsync(p => p.AgentId == agent.Id, 1, 50, cancellationToken: ct);
            dtos.Add(AgentMapper.ToDto(agent, config, permissions.Items, tools.Items));
        }

        return Result<PagedResult<AgentDto>>.Success(new PagedResult<AgentDto>
        {
            Items = dtos,
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        });
    }
}

public sealed class GetAgentQueryHandler : IRequestHandler<GetAgentQuery, Result<AgentDto>>
{
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<AgentConfig> _configs;
    private readonly IRepository<ToolPermission> _toolPermissions;
    private readonly IRepository<Tool> _tools;

    public GetAgentQueryHandler(
        IRepository<Agent> agents,
        IRepository<AgentConfig> configs,
        IRepository<ToolPermission> toolPermissions,
        IRepository<Tool> tools)
    {
        _agents = agents;
        _configs = configs;
        _toolPermissions = toolPermissions;
        _tools = tools;
    }

    public async Task<Result<AgentDto>> Handle(GetAgentQuery request, CancellationToken ct)
    {
        var agent = await _agents.GetByIdAsync(request.AgentId, ct);
        if (agent is null || agent.OrganizationId != request.OrganizationId)
        {
            return Result<AgentDto>.NotFound("Agent not found.");
        }

        var config = agent.CurrentConfigId is null
            ? null
            : await _configs.GetByIdAsync(agent.CurrentConfigId.Value, ct);
        var permissions = await _toolPermissions.ListAsync(p => p.AgentId == agent.Id, 1, 50, cancellationToken: ct);
        var tools = await _tools.ListAsync(null, 1, 50, cancellationToken: ct);
        return Result<AgentDto>.Success(AgentMapper.ToDto(agent, config, permissions.Items, tools.Items));
    }
}

public sealed class ListAgentExecutionsQueryHandler
    : IRequestHandler<ListAgentExecutionsQuery, Result<PagedResult<ExecutionDto>>>
{
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<ExecutionStep> _steps;

    public ListAgentExecutionsQueryHandler(
        IRepository<Agent> agents,
        IRepository<Execution> executions,
        IRepository<ExecutionStep> steps)
    {
        _agents = agents;
        _executions = executions;
        _steps = steps;
    }

    public async Task<Result<PagedResult<ExecutionDto>>> Handle(ListAgentExecutionsQuery request, CancellationToken ct)
    {
        var agent = await _agents.GetByIdAsync(request.AgentId, ct);
        if (agent is null || agent.OrganizationId != request.OrganizationId)
        {
            return Result<PagedResult<ExecutionDto>>.NotFound("Agent not found.");
        }

        var status = request.StatusFilter is null
            ? null
            : Executions.ExecutionMapper.FromContractStatus(request.StatusFilter);
        var page = await _executions.ListAsync(
            e => e.OrganizationId == request.OrganizationId
                && e.CurrentAgentId == request.AgentId
                && (status == null || e.Status == status),
            request.Pagination.SafePage,
            request.Pagination.SafePageSize,
            orderBy: q => q.OrderByDescending(e => e.CreatedAt),
            cancellationToken: ct);

        var dtos = new List<ExecutionDto>();
        foreach (var execution in page.Items)
        {
            var steps = await _steps.ListAsync(
                s => s.ExecutionId == execution.Id, 1, 200,
                orderBy: q => q.OrderBy(s => s.StepOrder), cancellationToken: ct);
            dtos.Add(Executions.ExecutionMapper.ToDto(execution, steps.Items, includeStepOutput: false));
        }

        return Result<PagedResult<ExecutionDto>>.Success(new PagedResult<ExecutionDto>
        {
            Items = dtos,
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        });
    }
}

public sealed class GetAgentTypesQueryHandler : IRequestHandler<GetAgentTypesQuery, Result<IReadOnlyList<AgentTypeDto>>>
{
    public Task<Result<IReadOnlyList<AgentTypeDto>>> Handle(GetAgentTypesQuery request, CancellationToken ct)
    {
        var types = AgentTypes.All
            .Select(t => new AgentTypeDto(AgentTypes.ToContractName(t), AgentTypes.DisplayName(t), AgentTypes.Description(t)))
            .ToList();
        return Task.FromResult(Result<IReadOnlyList<AgentTypeDto>>.Success(types));
    }
}
