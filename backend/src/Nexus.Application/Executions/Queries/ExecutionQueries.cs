using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Executions.DTOs;
using Nexus.Domain.Executions;

namespace Nexus.Application.Executions.Queries;

public sealed record ListExecutionsQuery(
    Guid OrganizationId,
    PaginationRequest Pagination,
    string? StatusFilter,
    Guid? WorkflowIdFilter,
    Guid? UserIdFilter)
    : IRequest<Result<PagedResult<ExecutionDto>>>;

public sealed record GetExecutionQuery(Guid OrganizationId, Guid ExecutionId)
    : IRequest<Result<ExecutionDto>>;

public sealed record GetExecutionStepQuery(Guid OrganizationId, Guid ExecutionId, string StepId)
    : IRequest<Result<ExecutionStepDto>>;

public sealed class ListExecutionsQueryHandler : IRequestHandler<ListExecutionsQuery, Result<PagedResult<ExecutionDto>>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<ExecutionStep> _steps;

    public ListExecutionsQueryHandler(IRepository<Execution> executions, IRepository<ExecutionStep> steps)
    {
        _executions = executions;
        _steps = steps;
    }

    public async Task<Result<PagedResult<ExecutionDto>>> Handle(ListExecutionsQuery request, CancellationToken ct)
    {
        var status = ExecutionMapper.FromContractStatus(request.StatusFilter);
        var page = await _executions.ListAsync(
            e => e.OrganizationId == request.OrganizationId
                && (status == null || e.Status == status)
                && (request.WorkflowIdFilter == null || e.WorkflowId == request.WorkflowIdFilter)
                && (request.UserIdFilter == null || e.TriggeredBy == request.UserIdFilter),
            request.Pagination.SafePage,
            request.Pagination.SafePageSize,
            orderBy: q => q.OrderByDescending(e => e.CreatedAt),
            cancellationToken: ct);

        var dtos = new List<ExecutionDto>();
        foreach (var execution in page.Items)
        {
            // List form (§9.4): step output omitted.
            var steps = await _steps.ListAsync(
                s => s.ExecutionId == execution.Id, 1, 200,
                orderBy: q => q.OrderBy(s => s.StepOrder), cancellationToken: ct);
            dtos.Add(ExecutionMapper.ToDto(execution, steps.Items, includeStepOutput: false));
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

public sealed class GetExecutionQueryHandler : IRequestHandler<GetExecutionQuery, Result<ExecutionDto>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<ExecutionStep> _steps;

    public GetExecutionQueryHandler(IRepository<Execution> executions, IRepository<ExecutionStep> steps)
    {
        _executions = executions;
        _steps = steps;
    }

    public async Task<Result<ExecutionDto>> Handle(GetExecutionQuery request, CancellationToken ct)
    {
        var execution = await _executions.GetByIdAsync(request.ExecutionId, ct);
        if (execution is null || execution.OrganizationId != request.OrganizationId)
        {
            return Result<ExecutionDto>.NotFound("Execution not found.");
        }

        var steps = await _steps.ListAsync(
            s => s.ExecutionId == execution.Id, 1, 200,
            orderBy: q => q.OrderBy(s => s.StepOrder), cancellationToken: ct);
        return Result<ExecutionDto>.Success(ExecutionMapper.ToDto(execution, steps.Items));
    }
}

public sealed class GetExecutionStepQueryHandler : IRequestHandler<GetExecutionStepQuery, Result<ExecutionStepDto>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<ExecutionStep> _steps;

    public GetExecutionStepQueryHandler(IRepository<Execution> executions, IRepository<ExecutionStep> steps)
    {
        _executions = executions;
        _steps = steps;
    }

    public async Task<Result<ExecutionStepDto>> Handle(GetExecutionStepQuery request, CancellationToken ct)
    {
        var execution = await _executions.GetByIdAsync(request.ExecutionId, ct);
        if (execution is null || execution.OrganizationId != request.OrganizationId)
        {
            return Result<ExecutionStepDto>.NotFound("Execution not found.");
        }

        ExecutionStep? step = await _steps.FirstOrDefaultAsync(
            s => s.ExecutionId == execution.Id && s.StepKey == request.StepId, ct);
        if (step is null && request.StepId.StartsWith("step-", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(request.StepId.AsSpan(5), out var order))
        {
            step = await _steps.FirstOrDefaultAsync(
                s => s.ExecutionId == execution.Id && s.StepOrder == order, ct);
        }

        if (step is null)
        {
            return Result<ExecutionStepDto>.NotFound("Step not found.");
        }

        return Result<ExecutionStepDto>.Success(
            ExecutionMapper.ToDto(execution, new[] { step }).Steps[0]);
    }
}
