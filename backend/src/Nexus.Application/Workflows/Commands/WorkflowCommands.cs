using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Executions.DTOs;
using Nexus.Application.Messaging;
using Nexus.Application.Workflows.DTOs;
using Nexus.Domain.Agents;
using Nexus.Domain.Executions;
using Nexus.Domain.Organizations;
using Nexus.Domain.Workflows;

namespace Nexus.Application.Workflows.Commands;

/// <summary>
/// Workflow definitions (contract §8) + execute (§9.3).
///
/// Versioning: every PUT that changes steps/mode creates a NEW row with
/// version + 1 (same OrganizationId + Name). The API's {workflowId} is
/// the id of any version row of the family; handlers resolve the family
/// by (OrganizationId, Name) and operate on the latest version unless
/// ?version= is given.
/// </summary>

public sealed record CreateWorkflowDefinitionCommand(
    Guid OrganizationId,
    WorkflowDefinitionUpsertModel Model,
    string? IdempotencyKey = null,
    Guid? UserId = null)
    : IRequest<Result<WorkflowDefinitionDto>>;

public sealed record GetWorkflowDefinitionQuery(
    Guid OrganizationId,
    Guid WorkflowId,
    int? Version = null)
    : IRequest<Result<WorkflowDefinitionDto>>;

public sealed record ListWorkflowDefinitionsQuery(
    Guid OrganizationId,
    PaginationRequest Pagination,
    string? StatusFilter = null,
    string? ModeFilter = null)
    : IRequest<Result<PagedResult<WorkflowDefinitionDto>>>;

public sealed record UpdateWorkflowDefinitionCommand(
    Guid OrganizationId,
    Guid WorkflowId,
    WorkflowDefinitionUpsertModel Model,
    Guid? UserId = null)
    : IRequest<Result<WorkflowDefinitionDto>>;

public sealed record PatchWorkflowDefinitionCommand(
    Guid OrganizationId,
    Guid WorkflowId,
    WorkflowDefinitionPatchModel Model,
    Guid? UserId = null)
    : IRequest<Result<WorkflowDefinitionDto>>;

public sealed record DeleteWorkflowDefinitionCommand(Guid OrganizationId, Guid WorkflowId)
    : IRequest<Result>;

public sealed record ExecuteWorkflowCommand(
    Guid OrganizationId,
    Guid WorkflowId,
    WorkflowExecuteModel Model,
    string? IdempotencyKey = null,
    Guid? UserId = null)
    : IRequest<Result<ExecutionAcceptedDto>>;

public sealed class CreateWorkflowDefinitionCommandValidator : AbstractValidator<CreateWorkflowDefinitionCommand>
{
    public CreateWorkflowDefinitionCommandValidator()
    {
        RuleFor(x => x.Model.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Model.Description).MaximumLength(1000);
        RuleFor(x => x.Model.Mode)
            .Must(m => WorkflowModes.All.Contains(m))
            .WithMessage("Mode must be sequential, parallel or conditional.");
        RuleFor(x => x.Model.Status)
            .Must(s => WorkflowDefinitionStatuses.FromContractName(s) is not null)
            .WithMessage("Status must be draft, active or archived.");
        RuleFor(x => x.Model.MaxExecutionTimeSeconds).GreaterThan(0);
        RuleFor(x => x.Model.MaxIterations).GreaterThan(0);
        RuleFor(x => x.Model.OnApprovalExpired)
            .Must(o => OnApprovalExpiredOptions.All.Contains(o))
            .WithMessage("on_approval_expired must be Cancel or Pause.");
        RuleFor(x => x.Model.Steps).NotEmpty().WithMessage("A workflow must have at least one step.");
    }
}

public sealed class UpdateWorkflowDefinitionCommandValidator : AbstractValidator<UpdateWorkflowDefinitionCommand>
{
    public UpdateWorkflowDefinitionCommandValidator()
    {
        RuleFor(x => x.Model.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Model.Description).MaximumLength(1000);
        RuleFor(x => x.Model.Mode)
            .Must(m => WorkflowModes.All.Contains(m))
            .WithMessage("Mode must be sequential, parallel or conditional.");
        RuleFor(x => x.Model.Status)
            .Must(s => WorkflowDefinitionStatuses.FromContractName(s) is not null)
            .WithMessage("Status must be draft, active or archived.");
        RuleFor(x => x.Model.MaxExecutionTimeSeconds).GreaterThan(0);
        RuleFor(x => x.Model.MaxIterations).GreaterThan(0);
        RuleFor(x => x.Model.OnApprovalExpired)
            .Must(o => OnApprovalExpiredOptions.All.Contains(o))
            .WithMessage("on_approval_expired must be Cancel or Pause.");
        RuleFor(x => x.Model.Steps).NotEmpty().WithMessage("A workflow must have at least one step.");
    }
}

public sealed class ExecuteWorkflowCommandValidator : AbstractValidator<ExecuteWorkflowCommand>
{
    public ExecuteWorkflowCommandValidator()
    {
        RuleFor(x => x.Model.Priority)
            .Must(p => p is null or "low" or "normal" or "high")
            .WithMessage("Priority must be low, normal or high.");
        RuleFor(x => x.Model.Input)
            .Must(i => i is null || i.Value.ValueKind == JsonValueKind.Object)
            .WithMessage("Input must be a JSON object.");
    }
}

/// <summary>Shared family resolution + agent checks for the workflow handlers.</summary>
public static class WorkflowFamily
{
    public static async Task<List<WorkflowDefinition>> LoadFamilyAsync(
        IRepository<WorkflowDefinition> definitions, Guid organizationId, Guid workflowId, CancellationToken ct)
    {
        var row = await definitions.GetByIdAsync(workflowId, ct);
        if (row is null || row.OrganizationId != organizationId)
        {
            return new List<WorkflowDefinition>();
        }

        var family = await definitions.ListAsync(
            d => d.OrganizationId == organizationId && d.Name == row.Name,
            1, 100, orderBy: q => q.OrderBy(d => d.Version), cancellationToken: ct);
        return family.Items.ToList();
    }

    public static WorkflowDefinition? Latest(IReadOnlyList<WorkflowDefinition> family) =>
        family.Count == 0 ? null : family.MaxBy(d => d.Version);

    /// <summary>
    /// Structural validation (422) + agent resolution. Every step ends up
    /// with a resolved AgentId: the request's agentId when given, else the
    /// org's agent of the step's agentType. Unknown agentId, agent of a
    /// different type, missing agent of the type, or a non-active agent
    /// all fail with 422 (contract §8.3).
    /// </summary>
    public static async Task<(WorkflowDefinitionModel? Model, Result<WorkflowDefinitionDto>? Error)> ValidateAndResolveAsync(
        WorkflowDefinitionUpsertModel upsert,
        IRepository<Agent> agents,
        Guid organizationId,
        CancellationToken ct)
    {
        var model = WorkflowDefinitionParser.FromUpsert(upsert);
        var structural = WorkflowStructure.Validate(model);
        if (structural.Count > 0)
        {
            return (null, Result<WorkflowDefinitionDto>.Failure(
                "unprocessable",
                string.Join(" ", structural.Select(e => $"{e.Code}: {e.Message}"))));
        }

        var resolvedSteps = new List<WorkflowStepModel>();
        foreach (var step in model.Steps)
        {
            Agent? agent;
            if (step.AgentId is not null)
            {
                agent = await agents.GetByIdAsync(step.AgentId.Value, ct);
                if (agent is null || agent.OrganizationId != organizationId)
                {
                    return (null, Result<WorkflowDefinitionDto>.Failure(
                        "unprocessable", $"Step {step.Id}: unknown agentId '{step.AgentId}'."));
                }

                if (agent.AgentType != step.AgentType)
                {
                    return (null, Result<WorkflowDefinitionDto>.Failure(
                        "unprocessable",
                        $"Step {step.Id}: agentId '{step.AgentId}' is a {agent.AgentType.ToLowerInvariant()} agent, not {step.AgentType.ToLowerInvariant()}."));
                }
            }
            else
            {
                agent = await agents.FirstOrDefaultAsync(
                    a => a.OrganizationId == organizationId && a.AgentType == step.AgentType, ct);
                if (agent is null)
                {
                    return (null, Result<WorkflowDefinitionDto>.Failure(
                        "unprocessable",
                        $"Step {step.Id}: no {step.AgentType.ToLowerInvariant()} agent exists in this organization."));
                }
            }

            if (agent.Status != AgentStatuses.Active)
            {
                return (null, Result<WorkflowDefinitionDto>.Failure(
                    "unprocessable",
                    $"Step {step.Id}: agent '{agent.Name}' is not active (status {agent.Status.ToLowerInvariant()})."));
            }

            resolvedSteps.Add(step with { AgentId = agent.Id });
        }

        return (model with { Steps = resolvedSteps }, null);
    }

    /// <summary>Re-checks agents are still active at execute time (contract §9.3: 422).</summary>
    public static async Task<Result<ExecutionAcceptedDto>?> CheckAgentsActiveAsync(
        WorkflowDefinitionModel model,
        IRepository<Agent> agents,
        Guid organizationId,
        CancellationToken ct)
    {
        foreach (var step in model.Steps)
        {
            if (step.AgentId is null)
            {
                continue;
            }

            var agent = await agents.GetByIdAsync(step.AgentId.Value, ct);
            if (agent is null || agent.OrganizationId != organizationId || agent.Status != AgentStatuses.Active)
            {
                return Result<ExecutionAcceptedDto>.Failure(
                    "unprocessable",
                    $"Step {step.Id}: the assigned agent is not active.");
            }
        }

        return null;
    }
}

public sealed class CreateWorkflowDefinitionCommandHandler
    : IRequestHandler<CreateWorkflowDefinitionCommand, Result<WorkflowDefinitionDto>>
{
    private readonly IRepository<WorkflowDefinition> _definitions;
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<Organization> _organizations;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAuditLogWriter _audit;

    public CreateWorkflowDefinitionCommandHandler(
        IRepository<WorkflowDefinition> definitions,
        IRepository<Agent> agents,
        IRepository<Organization> organizations,
        IIdempotencyStore idempotency,
        IAuditLogWriter audit)
    {
        _definitions = definitions;
        _agents = agents;
        _organizations = organizations;
        _idempotency = idempotency;
        _audit = audit;
    }

    public async Task<Result<WorkflowDefinitionDto>> Handle(CreateWorkflowDefinitionCommand request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<WorkflowDefinitionDto>.NotFound("Organization not found.");
        }

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"workflow-create:{request.IdempotencyKey}";
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null)
            {
                var replay = await _definitions.GetByIdAsync(existing.ResourceId, ct);
                if (replay is not null)
                {
                    return Result<WorkflowDefinitionDto>.Success(WorkflowMapper.ToDto(replay));
                }
            }
        }

        var nameTaken = await _definitions.AnyAsync(
            d => d.OrganizationId == request.OrganizationId && d.Name == request.Model.Name, ct);
        if (nameTaken)
        {
            return Result<WorkflowDefinitionDto>.Conflict(
                $"A workflow named '{request.Model.Name}' already exists — use PUT to create a new version.");
        }

        var (model, error) = await WorkflowFamily.ValidateAndResolveAsync(
            request.Model, _agents, request.OrganizationId, ct);
        if (error is not null || model is null)
        {
            return error!;
        }

        var definition = new WorkflowDefinition
        {
            OrganizationId = request.OrganizationId,
            Name = request.Model.Name,
            Description = request.Model.Description,
            Version = 1,
            Status = WorkflowDefinitionStatuses.FromContractName(request.Model.Status)!,
            DefinitionJson = WorkflowDefinitionParser.Serialize(model),
            MaxDurationSeconds = request.Model.MaxExecutionTimeSeconds,
            MaxIterations = request.Model.MaxIterations,
            OnApprovalExpired = request.Model.OnApprovalExpired,
            RequiresApproval = request.Model.RequiresApproval,
            CreatedBy = request.UserId,
        };
        await _definitions.AddAsync(definition, ct);
        await _definitions.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(definition.Id.ToString(), definition.Id), ct);
        }

        await _audit.WriteAsync(
            "workflow.created", request.OrganizationId, request.UserId,
            entityType: "WorkflowDefinition", entityId: definition.Id,
            detailsJson: JsonSerializer.Serialize(new { name = definition.Name, version = 1 }),
            cancellationToken: ct);

        return Result<WorkflowDefinitionDto>.Success(WorkflowMapper.ToDto(definition));
    }
}

public sealed class GetWorkflowDefinitionQueryHandler
    : IRequestHandler<GetWorkflowDefinitionQuery, Result<WorkflowDefinitionDto>>
{
    private readonly IRepository<WorkflowDefinition> _definitions;

    public GetWorkflowDefinitionQueryHandler(IRepository<WorkflowDefinition> definitions)
    {
        _definitions = definitions;
    }

    public async Task<Result<WorkflowDefinitionDto>> Handle(GetWorkflowDefinitionQuery request, CancellationToken ct)
    {
        var family = await WorkflowFamily.LoadFamilyAsync(
            _definitions, request.OrganizationId, request.WorkflowId, ct);
        if (family.Count == 0)
        {
            return Result<WorkflowDefinitionDto>.NotFound("Workflow not found.");
        }

        WorkflowDefinition? row = request.Version is null
            ? WorkflowFamily.Latest(family)
            : family.FirstOrDefault(d => d.Version == request.Version.Value);
        if (row is null)
        {
            return Result<WorkflowDefinitionDto>.NotFound($"Workflow version {request.Version} not found.");
        }

        return Result<WorkflowDefinitionDto>.Success(WorkflowMapper.ToDto(row));
    }
}

public sealed class ListWorkflowDefinitionsQueryHandler
    : IRequestHandler<ListWorkflowDefinitionsQuery, Result<PagedResult<WorkflowDefinitionDto>>>
{
    private readonly IRepository<WorkflowDefinition> _definitions;

    public ListWorkflowDefinitionsQueryHandler(IRepository<WorkflowDefinition> definitions)
    {
        _definitions = definitions;
    }

    public async Task<Result<PagedResult<WorkflowDefinitionDto>>> Handle(
        ListWorkflowDefinitionsQuery request, CancellationToken ct)
    {
        var status = WorkflowDefinitionStatuses.FromContractName(request.StatusFilter);
        // List shows the LATEST version of each family only: group by name
        // in memory (families are small; versions are retained, not listed).
        var page = await _definitions.ListAsync(
            d => d.OrganizationId == request.OrganizationId
                && (status == null || d.Status == status)
                && (request.Pagination.Search == null || d.Name.Contains(request.Pagination.Search)),
            1, int.MaxValue,
            orderBy: q => q.OrderByDescending(d => d.CreatedAt),
            cancellationToken: ct);
        var latest = page.Items
            .GroupBy(d => d.Name)
            .Select(g => g.MaxBy(d => d.Version)!)
            .Where(d => request.ModeFilter is null
                || WorkflowDefinitionParser.Parse(d.DefinitionJson).Mode == request.ModeFilter)
            .OrderByDescending(d => d.CreatedAt)
            .ToList();
        var paged = latest
            .Skip((request.Pagination.SafePage - 1) * request.Pagination.SafePageSize)
            .Take(request.Pagination.SafePageSize)
            .Select(WorkflowMapper.ToDto)
            .ToList();
        return Result<PagedResult<WorkflowDefinitionDto>>.Success(new PagedResult<WorkflowDefinitionDto>
        {
            Items = paged,
            Page = request.Pagination.SafePage,
            PageSize = request.Pagination.SafePageSize,
            TotalItems = latest.Count,
        });
    }
}

public sealed class UpdateWorkflowDefinitionCommandHandler
    : IRequestHandler<UpdateWorkflowDefinitionCommand, Result<WorkflowDefinitionDto>>
{
    private readonly IRepository<WorkflowDefinition> _definitions;
    private readonly IRepository<Agent> _agents;
    private readonly IAuditLogWriter _audit;

    public UpdateWorkflowDefinitionCommandHandler(
        IRepository<WorkflowDefinition> definitions,
        IRepository<Agent> agents,
        IAuditLogWriter audit)
    {
        _definitions = definitions;
        _agents = agents;
        _audit = audit;
    }

    public async Task<Result<WorkflowDefinitionDto>> Handle(UpdateWorkflowDefinitionCommand request, CancellationToken ct)
    {
        var family = await WorkflowFamily.LoadFamilyAsync(
            _definitions, request.OrganizationId, request.WorkflowId, ct);
        var latest = WorkflowFamily.Latest(family);
        if (latest is null)
        {
            return Result<WorkflowDefinitionDto>.NotFound("Workflow not found.");
        }

        if (latest.Status == WorkflowDefinitionStatuses.Archived)
        {
            return Result<WorkflowDefinitionDto>.Conflict("An archived workflow cannot be updated.");
        }

        // PUT renames are a new version of the SAME family only when the
        // name is unchanged; renaming to a name another family owns is a
        // conflict.
        if (!string.Equals(request.Model.Name, latest.Name, StringComparison.Ordinal)
            && await _definitions.AnyAsync(
                d => d.OrganizationId == request.OrganizationId && d.Name == request.Model.Name, ct))
        {
            return Result<WorkflowDefinitionDto>.Conflict(
                $"A workflow named '{request.Model.Name}' already exists.");
        }

        var (model, error) = await WorkflowFamily.ValidateAndResolveAsync(
            request.Model, _agents, request.OrganizationId, ct);
        if (error is not null || model is null)
        {
            return error!;
        }

        var definition = new WorkflowDefinition
        {
            OrganizationId = request.OrganizationId,
            Name = request.Model.Name,
            Description = request.Model.Description,
            Version = latest.Version + 1,
            Status = WorkflowDefinitionStatuses.FromContractName(request.Model.Status)!,
            DefinitionJson = WorkflowDefinitionParser.Serialize(model),
            MaxDurationSeconds = request.Model.MaxExecutionTimeSeconds,
            MaxIterations = request.Model.MaxIterations,
            OnApprovalExpired = request.Model.OnApprovalExpired,
            RequiresApproval = request.Model.RequiresApproval,
            CreatedBy = request.UserId,
        };
        await _definitions.AddAsync(definition, ct);
        await _definitions.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "workflow.updated", request.OrganizationId, request.UserId,
            entityType: "WorkflowDefinition", entityId: definition.Id,
            detailsJson: JsonSerializer.Serialize(new { name = definition.Name, version = definition.Version }),
            cancellationToken: ct);

        return Result<WorkflowDefinitionDto>.Success(WorkflowMapper.ToDto(definition));
    }
}

public sealed class PatchWorkflowDefinitionCommandHandler
    : IRequestHandler<PatchWorkflowDefinitionCommand, Result<WorkflowDefinitionDto>>
{
    private readonly IRepository<WorkflowDefinition> _definitions;
    private readonly IAuditLogWriter _audit;

    public PatchWorkflowDefinitionCommandHandler(
        IRepository<WorkflowDefinition> definitions,
        IAuditLogWriter audit)
    {
        _definitions = definitions;
        _audit = audit;
    }

    public async Task<Result<WorkflowDefinitionDto>> Handle(PatchWorkflowDefinitionCommand request, CancellationToken ct)
    {
        var family = await WorkflowFamily.LoadFamilyAsync(
            _definitions, request.OrganizationId, request.WorkflowId, ct);
        var latest = WorkflowFamily.Latest(family);
        if (latest is null)
        {
            return Result<WorkflowDefinitionDto>.NotFound("Workflow not found.");
        }

        // PATCH touches name/description/status ONLY (contract §8.6) —
        // steps/mode changes require PUT so a new version is created.
        if (request.Model.Name is not null
            && !string.Equals(request.Model.Name, latest.Name, StringComparison.Ordinal)
            && await _definitions.AnyAsync(
                d => d.OrganizationId == request.OrganizationId && d.Name == request.Model.Name, ct))
        {
            return Result<WorkflowDefinitionDto>.Conflict(
                $"A workflow named '{request.Model.Name}' already exists.");
        }

        if (request.Model.Name is not null)
        {
            var newName = request.Model.Name;
            foreach (var version in family)
            {
                version.Name = newName;
                version.UpdatedAt = DateTime.UtcNow;
                version.UpdatedBy = request.UserId;
                _definitions.Update(version);
            }

            latest.Name = newName;
        }

        if (request.Model.Description is not null)
        {
            latest.Description = request.Model.Description;
        }

        if (request.Model.Status is not null)
        {
            var status = WorkflowDefinitionStatuses.FromContractName(request.Model.Status);
            if (status is null)
            {
                return Result<WorkflowDefinitionDto>.Failure(
                    "unprocessable", "Status must be draft, active or archived.");
            }

            latest.Status = status;
        }

        latest.UpdatedAt = DateTime.UtcNow;
        latest.UpdatedBy = request.UserId;
        _definitions.Update(latest);
        await _definitions.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "workflow.patched", request.OrganizationId, request.UserId,
            entityType: "WorkflowDefinition", entityId: latest.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                name = latest.Name,
                status = WorkflowDefinitionStatuses.ToContractName(latest.Status),
            }),
            cancellationToken: ct);

        return Result<WorkflowDefinitionDto>.Success(WorkflowMapper.ToDto(latest));
    }
}

public sealed class DeleteWorkflowDefinitionCommandHandler
    : IRequestHandler<DeleteWorkflowDefinitionCommand, Result>
{
    private readonly IRepository<WorkflowDefinition> _definitions;
    private readonly IRepository<Execution> _executions;
    private readonly IAuditLogWriter _audit;

    public DeleteWorkflowDefinitionCommandHandler(
        IRepository<WorkflowDefinition> definitions,
        IRepository<Execution> executions,
        IAuditLogWriter audit)
    {
        _definitions = definitions;
        _executions = executions;
        _audit = audit;
    }

    public async Task<Result> Handle(DeleteWorkflowDefinitionCommand request, CancellationToken ct)
    {
        var family = await WorkflowFamily.LoadFamilyAsync(
            _definitions, request.OrganizationId, request.WorkflowId, ct);
        if (family.Count == 0)
        {
            return Result.NotFound("Workflow not found.");
        }

        var versionIds = family.Select(d => d.Id).ToHashSet();
        var running = await _executions.AnyAsync(
            e => e.WorkflowDefinitionId.HasValue && versionIds.Contains(e.WorkflowDefinitionId.Value)
                && (e.Status == ExecutionStatuses.Pending || e.Status == ExecutionStatuses.Running
                    || e.Status == ExecutionStatuses.Paused || e.Status == ExecutionStatuses.WaitingApproval),
            ct);
        if (running)
        {
            return Result.Conflict("Workflow has running executions and cannot be deleted.");
        }

        foreach (var version in family)
        {
            version.IsDeleted = true;
            version.DeletedAt = DateTime.UtcNow;
            _definitions.Update(version);
        }

        await _definitions.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "workflow.deleted", request.OrganizationId, null,
            entityType: "WorkflowDefinition", entityId: family[0].Id,
            detailsJson: JsonSerializer.Serialize(new { name = family[0].Name, versions = family.Count }),
            cancellationToken: ct);

        return Result.Success();
    }
}

public sealed class ExecuteWorkflowCommandHandler
    : IRequestHandler<ExecuteWorkflowCommand, Result<ExecutionAcceptedDto>>
{
    private readonly IRepository<WorkflowDefinition> _definitions;
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<Organization> _organizations;
    private readonly IAgentConfigSnapshotBuilder _snapshotBuilder;
    private readonly IExecutionCommandPublisher _publisher;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAuditLogWriter _audit;

    public ExecuteWorkflowCommandHandler(
        IRepository<WorkflowDefinition> definitions,
        IRepository<Agent> agents,
        IRepository<Execution> executions,
        IRepository<Organization> organizations,
        IAgentConfigSnapshotBuilder snapshotBuilder,
        IExecutionCommandPublisher publisher,
        IIdempotencyStore idempotency,
        IAuditLogWriter audit)
    {
        _definitions = definitions;
        _agents = agents;
        _executions = executions;
        _organizations = organizations;
        _snapshotBuilder = snapshotBuilder;
        _publisher = publisher;
        _idempotency = idempotency;
        _audit = audit;
    }

    public async Task<Result<ExecutionAcceptedDto>> Handle(ExecuteWorkflowCommand request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<ExecutionAcceptedDto>.NotFound("Organization not found.");
        }

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"exec-workflow:{request.IdempotencyKey}";
        var bodyHash = HashHelper.Sha256Hex(
            $"{request.OrganizationId}|{request.WorkflowId}|{request.Model.Input?.GetRawText()}|{request.Model.Priority}");
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.BodyHash != bodyHash)
                {
                    return Result<ExecutionAcceptedDto>.Failure(
                        "idempotency_conflict", "The same Idempotency-Key was used with a different request body.");
                }

                var replay = await _executions.GetByIdAsync(existing.ResourceId, ct);
                if (replay is not null)
                {
                    return Result<ExecutionAcceptedDto>.Success(ToAccepted(replay));
                }
            }
        }

        var family = await WorkflowFamily.LoadFamilyAsync(
            _definitions, request.OrganizationId, request.WorkflowId, ct);
        var definition = WorkflowFamily.Latest(family);
        if (definition is null)
        {
            return Result<ExecutionAcceptedDto>.NotFound("Workflow not found.");
        }

        if (!definition.IsActive)
        {
            return Result<ExecutionAcceptedDto>.Conflict(
                $"Workflow is {WorkflowDefinitionStatuses.ToContractName(definition.Status)} — only active workflows can be executed.");
        }

        var model = WorkflowDefinitionParser.Parse(definition.DefinitionJson);
        var agentError = await WorkflowFamily.CheckAgentsActiveAsync(
            model, _agents, request.OrganizationId, ct);
        if (agentError is not null)
        {
            return agentError;
        }

        var userId = request.UserId ?? Guid.Empty;
        var language = organization.DefaultLanguage ?? "ar";
        var priority = request.Model.Priority ?? "normal";
        var input = BuildInput(request.Model.Input);

        var agentConfigs = await _snapshotBuilder.BuildAsync(request.OrganizationId, ct);

        var execution = new Execution
        {
            OrganizationId = request.OrganizationId,
            WorkflowDefinitionId = definition.Id,
            WorkflowDefinitionVersion = definition.Version,
            TriggeredBy = userId,
            TriggerType = "Manual",
            ClientRequestId = request.IdempotencyKey,
            Status = ExecutionStatuses.Pending,
            InputJson = JsonSerializer.Serialize(input),
            CreatedBy = userId,
        };
        await _executions.AddAsync(execution, ct);

        // The AI service builds its LangGraph from this definition
        // (messaging §3.4 execution.start: workflowDefinition carries the
        // full definition; limits + on_approval_expired included).
        var commandData = new Dictionary<string, object?>
        {
            ["executionId"] = execution.Id.ToString(),
            ["task"] = definition.Name,
            ["input"] = input,
            ["priority"] = priority,
            ["language"] = language,
            ["agentConfigs"] = agentConfigs,
            ["workflowDefinition"] = JsonSerializer.Deserialize<JsonElement>(
                WorkflowDefinitionParser.Serialize(model)),
            ["workflowDefinitionId"] = definition.Id.ToString(),
            ["workflowDefinitionVersion"] = definition.Version,
        };
        await _publisher.PublishAsync(
            "execution.start",
            MessagingEnvelope.BuildCommand(
                "execution.start", request.OrganizationId, execution.Id, userId,
                commandData, idempotencyKey: request.IdempotencyKey),
            request.OrganizationId,
            exchange: "nexus.commands",
            ct);

        var eventData = new Dictionary<string, object?>
        {
            ["executionId"] = execution.Id.ToString(),
            ["workflowId"] = definition.Id.ToString(),
            ["workflowVersion"] = definition.Version,
            ["workflowName"] = definition.Name,
            ["userId"] = userId.ToString(),
            ["status"] = "queued",
            ["priority"] = priority,
            ["input"] = input,
        };
        await _publisher.PublishAsync(
            "execution.started",
            MessagingEnvelope.BuildEvent(
                "execution.started", request.OrganizationId, execution.Id, userId, eventData),
            request.OrganizationId,
            ct: ct);

        await _executions.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(bodyHash, execution.Id), ct);
        }

        await _audit.WriteAsync(
            "execution.started", request.OrganizationId, userId,
            entityType: "Execution", entityId: execution.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                workflowDefinitionId = definition.Id,
                workflowDefinitionVersion = definition.Version,
                priority,
                language,
            }),
            cancellationToken: ct);

        return Result<ExecutionAcceptedDto>.Success(ToAccepted(execution));
    }

    private static Dictionary<string, object?> BuildInput(JsonElement? input)
    {
        var result = new Dictionary<string, object?>();
        if (input is { ValueKind: JsonValueKind.Object } element)
        {
            foreach (var property in element.EnumerateObject())
            {
                result[property.Name] = property.Value.Clone();
            }
        }

        return result;
    }

    private static ExecutionAcceptedDto ToAccepted(Execution execution) => new(
        execution.Id,
        execution.OrganizationId,
        execution.WorkflowDefinitionId,
        execution.WorkflowDefinitionVersion,
        ExecutionStatuses.ToContractName(execution.Status),
        execution.CreatedAt);
}
