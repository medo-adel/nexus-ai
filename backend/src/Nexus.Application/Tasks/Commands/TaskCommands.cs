using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Tasks.DTOs;
using Nexus.Domain.Executions;
using Nexus.Domain.Organizations;
using Nexus.Domain.Workflows;
using DomainTask = Nexus.Domain.Workflows.Task;

namespace Nexus.Application.Tasks.Commands;

/// <summary>Tasks (contract §12). A task is a human-visible work item — not an execution step.</summary>

public sealed record CreateTaskCommand(
    Guid OrganizationId,
    TaskCreateModel Model,
    string? IdempotencyKey = null,
    Guid? UserId = null)
    : IRequest<Result<TaskDto>>;

public sealed record GetTaskQuery(Guid OrganizationId, Guid TaskId)
    : IRequest<Result<TaskDto>>;

public sealed record ListTasksQuery(
    Guid OrganizationId,
    PaginationRequest Pagination,
    string? StatusFilter = null,
    Guid? AssigneeFilter = null,
    string? PriorityFilter = null)
    : IRequest<Result<PagedResult<TaskDto>>>;

public sealed record PatchTaskCommand(
    Guid OrganizationId,
    Guid TaskId,
    TaskPatchModel Model,
    Guid? UserId = null)
    : IRequest<Result<TaskDto>>;

public sealed record DeleteTaskCommand(Guid OrganizationId, Guid TaskId)
    : IRequest<Result>;

public sealed record AssignTaskCommand(
    Guid OrganizationId,
    Guid TaskId,
    Guid AssigneeId,
    Guid? UserId = null)
    : IRequest<Result<TaskDto>>;

public sealed class CreateTaskCommandValidator : AbstractValidator<CreateTaskCommand>
{
    public CreateTaskCommandValidator()
    {
        RuleFor(x => x.Model.Title).NotEmpty().MaximumLength(300);
        RuleFor(x => x.Model.Priority)
            .Must(p => p is null || TaskPriorities.FromContractName(p) is not null)
            .WithMessage("Priority must be low, normal, high or urgent.");
    }
}

public sealed class PatchTaskCommandValidator : AbstractValidator<PatchTaskCommand>
{
    public PatchTaskCommandValidator()
    {
        RuleFor(x => x.Model.Title).MaximumLength(300).When(x => x.Model.Title is not null);
        RuleFor(x => x.Model.Status)
            .Must(s => s is null || TaskStatuses.FromContractName(s) is not null)
            .WithMessage("Status must be open, in_progress, waiting_approval, completed or cancelled.");
        RuleFor(x => x.Model.Priority)
            .Must(p => p is null || TaskPriorities.FromContractName(p) is not null)
            .WithMessage("Priority must be low, normal, high or urgent.");
    }
}

public sealed class CreateTaskCommandHandler : IRequestHandler<CreateTaskCommand, Result<TaskDto>>
{
    private readonly IRepository<DomainTask> _tasks;
    private readonly IRepository<Organization> _organizations;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAuditLogWriter _audit;

    public CreateTaskCommandHandler(
        IRepository<DomainTask> tasks,
        IRepository<Organization> organizations,
        IIdempotencyStore idempotency,
        IAuditLogWriter audit)
    {
        _tasks = tasks;
        _organizations = organizations;
        _idempotency = idempotency;
        _audit = audit;
    }

    public async Task<Result<TaskDto>> Handle(CreateTaskCommand request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<TaskDto>.NotFound("Organization not found.");
        }

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"task-create:{request.IdempotencyKey}";
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null)
            {
                var replay = await _tasks.GetByIdAsync(existing.ResourceId, ct);
                if (replay is not null)
                {
                    return Result<TaskDto>.Success(TaskMapper.ToDto(replay));
                }
            }
        }

        // Assignee membership is enforced by Assign (§12.7); create
        // accepts the id as given.
        var task = new DomainTask
        {
            OrganizationId = request.OrganizationId,
            WorkflowId = request.Model.WorkflowId,
            Title = request.Model.Title,
            Description = request.Model.Description,
            Status = TaskStatuses.Open,
            Priority = TaskPriorities.FromContractName(request.Model.Priority) ?? TaskPriorities.Normal,
            AssignedTo = request.Model.AssigneeId,
            DueAt = request.Model.DueAt,
            CreatedBy = request.UserId ?? Guid.Empty,
        };
        await _tasks.AddAsync(task, ct);
        await _tasks.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(task.Id.ToString(), task.Id), ct);
        }

        await _audit.WriteAsync(
            "task.created", request.OrganizationId, request.UserId,
            entityType: "Task", entityId: task.Id,
            detailsJson: JsonSerializer.Serialize(new { title = task.Title }),
            cancellationToken: ct);

        return Result<TaskDto>.Success(TaskMapper.ToDto(task));
    }
}

public sealed class GetTaskQueryHandler : IRequestHandler<GetTaskQuery, Result<TaskDto>>
{
    private readonly IRepository<DomainTask> _tasks;
    private readonly IRepository<Execution> _executions;

    public GetTaskQueryHandler(IRepository<DomainTask> tasks, IRepository<Execution> executions)
    {
        _tasks = tasks;
        _executions = executions;
    }

    public async Task<Result<TaskDto>> Handle(GetTaskQuery request, CancellationToken ct)
    {
        var task = await _tasks.GetByIdAsync(request.TaskId, ct);
        if (task is null || task.OrganizationId != request.OrganizationId)
        {
            return Result<TaskDto>.NotFound("Task not found.");
        }

        var execution = await _executions.FirstOrDefaultAsync(
            e => e.TaskId == task.Id, ct);
        return Result<TaskDto>.Success(TaskMapper.ToDto(task, execution?.Id));
    }
}

public sealed class ListTasksQueryHandler : IRequestHandler<ListTasksQuery, Result<PagedResult<TaskDto>>>
{
    private readonly IRepository<DomainTask> _tasks;

    public ListTasksQueryHandler(IRepository<DomainTask> tasks)
    {
        _tasks = tasks;
    }

    public async Task<Result<PagedResult<TaskDto>>> Handle(ListTasksQuery request, CancellationToken ct)
    {
        var status = TaskStatuses.FromContractName(request.StatusFilter);
        var priority = TaskPriorities.FromContractName(request.PriorityFilter);
        var page = await _tasks.ListAsync(
            t => t.OrganizationId == request.OrganizationId
                && (status == null || t.Status == status)
                && (request.AssigneeFilter == null || t.AssignedTo == request.AssigneeFilter)
                && (priority == null || t.Priority == priority),
            request.Pagination.SafePage,
            request.Pagination.SafePageSize,
            orderBy: q => q.OrderByDescending(t => t.CreatedAt),
            cancellationToken: ct);
        return Result<PagedResult<TaskDto>>.Success(new PagedResult<TaskDto>
        {
            Items = page.Items.Select(t => TaskMapper.ToDto(t)).ToList(),
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        });
    }
}

public sealed class PatchTaskCommandHandler : IRequestHandler<PatchTaskCommand, Result<TaskDto>>
{
    private readonly IRepository<DomainTask> _tasks;
    private readonly IAuditLogWriter _audit;

    public PatchTaskCommandHandler(IRepository<DomainTask> tasks, IAuditLogWriter audit)
    {
        _tasks = tasks;
        _audit = audit;
    }

    public async Task<Result<TaskDto>> Handle(PatchTaskCommand request, CancellationToken ct)
    {
        var task = await _tasks.GetByIdAsync(request.TaskId, ct);
        if (task is null || task.OrganizationId != request.OrganizationId)
        {
            return Result<TaskDto>.NotFound("Task not found.");
        }

        // Contract §12.5: a completed/cancelled task accepts no change
        // except re-open (completed → open).
        if (request.Model.Status is not null)
        {
            var target = TaskStatuses.FromContractName(request.Model.Status)!;
            if (task.Status is TaskStatuses.Completed or TaskStatuses.Cancelled
                && !(task.Status == TaskStatuses.Completed && target == TaskStatuses.Open))
            {
                return Result<TaskDto>.Conflict(
                    $"Task is {TaskStatuses.ToContractName(task.Status)} and cannot be changed.");
            }

            if (!task.TryTransitionTo(target))
            {
                return Result<TaskDto>.Conflict(
                    $"Task in status '{TaskStatuses.ToContractName(task.Status)}' cannot move to '{request.Model.Status}'.");
            }
        }

        if (request.Model.Title is not null)
        {
            task.Title = request.Model.Title;
        }

        if (request.Model.Description is not null)
        {
            task.Description = request.Model.Description;
        }

        if (request.Model.Priority is not null)
        {
            task.Priority = TaskPriorities.FromContractName(request.Model.Priority)!;
        }

        if (request.Model.DueAt is not null)
        {
            task.DueAt = request.Model.DueAt;
        }

        task.UpdatedAt = DateTime.UtcNow;
        task.UpdatedBy = request.UserId;
        _tasks.Update(task);
        await _tasks.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "task.updated", request.OrganizationId, request.UserId,
            entityType: "Task", entityId: task.Id,
            detailsJson: JsonSerializer.Serialize(new { status = TaskStatuses.ToContractName(task.Status) }),
            cancellationToken: ct);

        return Result<TaskDto>.Success(TaskMapper.ToDto(task));
    }
}

public sealed class DeleteTaskCommandHandler : IRequestHandler<DeleteTaskCommand, Result>
{
    private readonly IRepository<DomainTask> _tasks;
    private readonly IAuditLogWriter _audit;

    public DeleteTaskCommandHandler(IRepository<DomainTask> tasks, IAuditLogWriter audit)
    {
        _tasks = tasks;
        _audit = audit;
    }

    public async Task<Result> Handle(DeleteTaskCommand request, CancellationToken ct)
    {
        var task = await _tasks.GetByIdAsync(request.TaskId, ct);
        if (task is null || task.OrganizationId != request.OrganizationId)
        {
            return Result.NotFound("Task not found.");
        }

        task.IsDeleted = true;
        task.DeletedAt = DateTime.UtcNow;
        _tasks.Update(task);
        await _tasks.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "task.deleted", request.OrganizationId, null,
            entityType: "Task", entityId: task.Id,
            detailsJson: JsonSerializer.Serialize(new { title = task.Title }),
            cancellationToken: ct);

        return Result.Success();
    }
}

public sealed class AssignTaskCommandHandler : IRequestHandler<AssignTaskCommand, Result<TaskDto>>
{
    private readonly IRepository<DomainTask> _tasks;
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IAuditLogWriter _audit;

    public AssignTaskCommandHandler(
        IRepository<DomainTask> tasks,
        IRepository<OrganizationMembership> memberships,
        IAuditLogWriter audit)
    {
        _tasks = tasks;
        _memberships = memberships;
        _audit = audit;
    }

    public async Task<Result<TaskDto>> Handle(AssignTaskCommand request, CancellationToken ct)
    {
        var task = await _tasks.GetByIdAsync(request.TaskId, ct);
        if (task is null || task.OrganizationId != request.OrganizationId)
        {
            return Result<TaskDto>.NotFound("Task not found.");
        }

        // Contract §12.7: 404 when the assignee is not a member of the org.
        // Only Active members can act (OrganizationMembership.Status).
        var isMember = await _memberships.AnyAsync(
            m => m.OrganizationId == request.OrganizationId && m.UserId == request.AssigneeId
                && m.Status == "Active", ct);
        if (!isMember)
        {
            return Result<TaskDto>.NotFound("Assignee is not a member of the organization.");
        }

        task.AssignedTo = request.AssigneeId;
        task.UpdatedAt = DateTime.UtcNow;
        task.UpdatedBy = request.UserId;
        _tasks.Update(task);
        await _tasks.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "task.assigned", request.OrganizationId, request.UserId,
            entityType: "Task", entityId: task.Id,
            detailsJson: JsonSerializer.Serialize(new { assigneeId = request.AssigneeId }),
            cancellationToken: ct);

        return Result<TaskDto>.Success(TaskMapper.ToDto(task));
    }
}
