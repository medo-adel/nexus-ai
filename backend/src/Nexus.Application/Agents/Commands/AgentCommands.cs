using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Agents.DTOs;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Domain.Agents;
using Nexus.Domain.Executions;

namespace Nexus.Application.Agents.Commands;

/// <summary>Full agent shape for create / PUT (contract §6.1, without id/org/timestamps).</summary>
public sealed record AgentUpsertModel(
    string AgentType,
    string Name,
    string? Description,
    string Status,
    AgentLlmDto Llm,
    IReadOnlyList<AgentToolDto> Tools,
    AgentMemoryDto Memory,
    AgentLimitsDto Limits,
    AgentStructuredOutputDto StructuredOutput);

/// <summary>Partial update for PATCH / configure (§6.6). Null = unchanged.</summary>
public sealed record AgentPatchModel(
    string? Status,
    string? LlmModel,
    decimal? LlmTemperature,
    int? LlmMaxTokens,
    IReadOnlyList<AgentToolDto>? Tools,
    AgentMemoryDto? Memory,
    AgentLimitsDto? Limits,
    AgentStructuredOutputDto? StructuredOutput);

public sealed record CreateAgentCommand(
    Guid OrganizationId,
    AgentUpsertModel Model,
    string? IdempotencyKey = null,
    Guid? UserId = null)
    : IRequest<Result<AgentDto>>;

public sealed record UpdateAgentCommand(
    Guid OrganizationId,
    Guid AgentId,
    AgentUpsertModel Model,
    Guid? UserId = null)
    : IRequest<Result<AgentDto>>;

public sealed record PatchAgentCommand(
    Guid OrganizationId,
    Guid AgentId,
    AgentPatchModel Model,
    Guid? UserId = null)
    : IRequest<Result<AgentDto>>;

public sealed record DeleteAgentCommand(Guid OrganizationId, Guid AgentId, Guid? UserId = null)
    : IRequest<Result>;

public sealed class AgentUpsertValidator : AbstractValidator<AgentUpsertModel>
{
    public AgentUpsertValidator()
    {
        RuleFor(x => x.AgentType)
            .Must(t => AgentTypes.FromContractName(t) is not null)
            .WithMessage("AgentType must be one of: supervisor, planning, research, developer, database, testing, reviewer, documentation, analyst.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Description).MaximumLength(1000);
        RuleFor(x => x.Status)
            .Must(s => AgentStatuses.All.Any(a => string.Equals(a, s, StringComparison.OrdinalIgnoreCase)))
            .WithMessage("Status must be draft, active, paused or disabled.");
        RuleFor(x => x.Llm.Provider).Must(p => p is "ollama")
            .WithMessage("Llm.Provider must be 'ollama' in v1.");
        RuleFor(x => x.Llm.Model).NotEmpty().MaximumLength(100)
            .Must(m => m != "nomic-embed-text:latest")
            .WithMessage("The embedding model (nomic-embed-text:latest) is not an agent LLM.");
        RuleFor(x => x.Llm.Temperature).InclusiveBetween(0m, 2m);
        RuleFor(x => x.Llm.MaxTokens).GreaterThan(0);
        RuleFor(x => x.Limits.TokenBudget).GreaterThan(0);
        RuleFor(x => x.Limits.TimeoutSeconds).GreaterThan(0);
        RuleFor(x => x.Limits.MaxRetries).InclusiveBetween(0, 5);
        RuleFor(x => x.Limits.MaxIterations).GreaterThan(0);
        RuleForEach(x => x.Tools).ChildRules(t =>
        {
            t.RuleFor(x => x.Tool)
                .Must(code => ToolCodes.All.Contains(code))
                .WithMessage("Unknown tool. Only web_search, email and database_readonly exist in v1.");
        });
    }
}

public sealed class CreateAgentCommandValidator : AbstractValidator<CreateAgentCommand>
{
    public CreateAgentCommandValidator()
    {
        RuleFor(x => x.Model).SetValidator(new AgentUpsertValidator());
    }
}

public sealed class UpdateAgentCommandValidator : AbstractValidator<UpdateAgentCommand>
{
    public UpdateAgentCommandValidator()
    {
        RuleFor(x => x.Model).SetValidator(new AgentUpsertValidator());
    }
}

public sealed class PatchAgentCommandValidator : AbstractValidator<PatchAgentCommand>
{
    public PatchAgentCommandValidator()
    {
        RuleFor(x => x.Model.Status)
            .Must(s => s is null || AgentStatuses.All.Any(a => string.Equals(a, s, StringComparison.OrdinalIgnoreCase)))
            .WithMessage("Status must be draft, active, paused or disabled.");
        RuleFor(x => x.Model.LlmTemperature).InclusiveBetween(0m, 2m).When(x => x.Model.LlmTemperature.HasValue);
        RuleFor(x => x.Model.LlmMaxTokens).GreaterThan(0).When(x => x.Model.LlmMaxTokens.HasValue);
        RuleFor(x => x.Model.LlmModel).MaximumLength(100)
            .Must(m => m is null || m != "nomic-embed-text:latest")
            .WithMessage("The embedding model (nomic-embed-text:latest) is not an agent LLM.");
        RuleFor(x => x.Model.Limits!.TokenBudget).GreaterThan(0).When(x => x.Model.Limits is not null);
        RuleFor(x => x.Model.Limits!.TimeoutSeconds).GreaterThan(0).When(x => x.Model.Limits is not null);
        RuleFor(x => x.Model.Limits!.MaxRetries).InclusiveBetween(0, 5).When(x => x.Model.Limits is not null);
        RuleFor(x => x.Model.Limits!.MaxIterations).GreaterThan(0).When(x => x.Model.Limits is not null);
    }
}

/// <summary>Shared agent write logic: config versioning + tool grants.</summary>
public abstract class AgentWriteHandlerBase
{
    protected static async Task<AgentConfig> CreateConfigVersionAsync(
        IRepository<AgentConfig> configs,
        Agent agent,
        AgentConfig? current,
        AgentUpsertModel model,
        Guid? userId,
        CancellationToken ct)
    {
        var version = current?.Version + 1 ?? 1;
        if (current is not null)
        {
            current.IsActive = false;
            configs.Update(current);
        }

        var next = new AgentConfig
        {
            OrganizationId = agent.OrganizationId,
            AgentId = agent.Id,
            Version = version,
            IsActive = true,
            LlmProvider = model.Llm.Provider,
            LlmModel = model.Llm.Model,
            EmbeddingModel = current?.EmbeddingModel ?? "nomic-embed-text:latest",
            SystemInstructions = current?.SystemInstructions ?? string.Empty,
            Temperature = model.Llm.Temperature,
            MaxTokensPerCall = model.Llm.MaxTokens,
            TokenBudgetPerExecution = model.Limits.TokenBudget,
            TimeoutSeconds = model.Limits.TimeoutSeconds,
            MaxRetries = model.Limits.MaxRetries,
            MemoryConfigJson = AgentMapper.BuildMemoryConfigJson(model.Memory, model.Limits.MaxIterations),
            StructuredOutputSchemaJson = AgentMapper.BuildStructuredOutputJson(model.StructuredOutput),
            CreatedBy = userId,
        };
        await configs.AddAsync(next, ct);
        return next;
    }

    protected static async Task ReplaceToolGrantsAsync(
        IRepository<ToolPermission> toolPermissions,
        IRepository<Tool> tools,
        Agent agent,
        IReadOnlyList<AgentToolDto> requested,
        Guid? userId,
        CancellationToken ct)
    {
        var catalog = await tools.ListAsync(null, 1, 50, cancellationToken: ct);
        var byCode = catalog.Items.ToDictionary(t => t.Code, t => t.Id);
        var existing = await toolPermissions.ListAsync(
            p => p.AgentId == agent.Id, 1, 50, cancellationToken: ct);
        foreach (var row in existing.Items)
        {
            toolPermissions.Remove(row);
        }

        foreach (var tool in requested)
        {
            if (!byCode.TryGetValue(tool.Tool, out var toolId))
            {
                continue;
            }

            await toolPermissions.AddAsync(new ToolPermission
            {
                OrganizationId = agent.OrganizationId,
                AgentId = agent.Id,
                ToolId = toolId,
                IsAllowed = tool.Enabled,
                CreatedBy = userId,
            }, ct);
        }
    }

    protected static string Capitalize(string value) =>
        string.IsNullOrEmpty(value) ? value : char.ToUpperInvariant(value[0]) + value[1..].ToLowerInvariant();

    protected static bool ConfigDiffers(AgentConfig? current, AgentUpsertModel model)
    {
        if (current is null)
        {
            return true;
        }

        var (memory, maxIterations, schemaName) = AgentMapper.ParseConfigJson(current);
        return current.LlmProvider != model.Llm.Provider
            || current.LlmModel != model.Llm.Model
            || current.Temperature != model.Llm.Temperature
            || current.MaxTokensPerCall != model.Llm.MaxTokens
            || current.TokenBudgetPerExecution != model.Limits.TokenBudget
            || current.TimeoutSeconds != model.Limits.TimeoutSeconds
            || current.MaxRetries != model.Limits.MaxRetries
            || memory != model.Memory
            || maxIterations != model.Limits.MaxIterations
            || schemaName != (model.StructuredOutput.Enabled ? model.StructuredOutput.SchemaName : null);
    }
}

public sealed class CreateAgentCommandHandler : AgentWriteHandlerBase,
    IRequestHandler<CreateAgentCommand, Result<AgentDto>>
{
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<AgentConfig> _configs;
    private readonly IRepository<ToolPermission> _toolPermissions;
    private readonly IRepository<Tool> _tools;
    private readonly IRepository<Domain.Organizations.Organization> _organizations;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAuditLogWriter _audit;

    public CreateAgentCommandHandler(
        IRepository<Agent> agents,
        IRepository<AgentConfig> configs,
        IRepository<ToolPermission> toolPermissions,
        IRepository<Tool> tools,
        IRepository<Domain.Organizations.Organization> organizations,
        IIdempotencyStore idempotency,
        IAuditLogWriter audit)
    {
        _agents = agents;
        _configs = configs;
        _toolPermissions = toolPermissions;
        _tools = tools;
        _organizations = organizations;
        _idempotency = idempotency;
        _audit = audit;
    }

    public async Task<Result<AgentDto>> Handle(CreateAgentCommand request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<AgentDto>.NotFound("Organization not found.");
        }

        var agentType = AgentTypes.FromContractName(request.Model.AgentType)!;

        // Idempotency replay (§3.8): same key + same body -> the same agent.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"agent-create:{request.IdempotencyKey}";
        var bodyHash = HashHelper.Sha256Hex($"{request.OrganizationId}|{agentType}|{request.Model.Name}");
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.BodyHash != bodyHash)
                {
                    return Result<AgentDto>.Failure(
                        "idempotency_conflict", "The same Idempotency-Key was used with a different request body.");
                }

                var replay = await _agents.GetByIdAsync(existing.ResourceId, ct);
                if (replay is not null)
                {
                    return Result<AgentDto>.Success(await ToDtoAsync(replay, ct));
                }
            }
        }

        // One row per (org, agent_type) while active (entities §6.1).
        if (await _agents.AnyAsync(a => a.OrganizationId == request.OrganizationId && a.AgentType == agentType, ct))
        {
            return Result<AgentDto>.Conflict($"An agent of type '{request.Model.AgentType}' already exists in this organization.");
        }

        var agent = new Agent
        {
            OrganizationId = request.OrganizationId,
            AgentType = agentType,
            Name = request.Model.Name.Trim(),
            Description = request.Model.Description,
            Status = Capitalize(request.Model.Status),
            CreatedBy = request.UserId,
        };
        await _agents.AddAsync(agent, ct);

        var config = await CreateConfigVersionAsync(_configs, agent, null, request.Model, request.UserId, ct);
        agent.CurrentConfigId = config.Id;
        _agents.Update(agent);

        await ReplaceToolGrantsAsync(_toolPermissions, _tools, agent, request.Model.Tools, request.UserId, ct);
        await _agents.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(bodyHash, agent.Id), ct);
        }

        // Phase 8 audit completeness (§14.2): agent.created was never written.
        await _audit.WriteAsync(
            "agent.created", request.OrganizationId, request.UserId,
            entityType: "Agent", entityId: agent.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                agentType = AgentTypes.ToContractName(agent.AgentType),
                name = agent.Name,
                status = agent.Status,
            }),
            cancellationToken: ct);

        return Result<AgentDto>.Success(await ToDtoAsync(agent, ct));
    }

    private async Task<AgentDto> ToDtoAsync(Agent agent, CancellationToken ct)
    {
        var config = agent.CurrentConfigId is null
            ? null
            : await _configs.GetByIdAsync(agent.CurrentConfigId.Value, ct);
        var permissions = await _toolPermissions.ListAsync(p => p.AgentId == agent.Id, 1, 50, cancellationToken: ct);
        var tools = await _tools.ListAsync(null, 1, 50, cancellationToken: ct);
        return AgentMapper.ToDto(agent, config, permissions.Items, tools.Items);
    }
}

public sealed class UpdateAgentCommandHandler : AgentWriteHandlerBase,
    IRequestHandler<UpdateAgentCommand, Result<AgentDto>>
{
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<AgentConfig> _configs;
    private readonly IRepository<ToolPermission> _toolPermissions;
    private readonly IRepository<Tool> _tools;

    private readonly IAuditLogWriter _audit;

    public UpdateAgentCommandHandler(
        IRepository<Agent> agents,
        IRepository<AgentConfig> configs,
        IRepository<ToolPermission> toolPermissions,
        IRepository<Tool> tools,
        IAuditLogWriter audit)
    {
        _agents = agents;
        _configs = configs;
        _toolPermissions = toolPermissions;
        _tools = tools;
        _audit = audit;
    }

    public async Task<Result<AgentDto>> Handle(UpdateAgentCommand request, CancellationToken ct)
    {
        var agent = await _agents.GetByIdAsync(request.AgentId, ct);
        if (agent is null || agent.OrganizationId != request.OrganizationId)
        {
            return Result<AgentDto>.NotFound("Agent not found.");
        }

        var agentType = AgentTypes.FromContractName(request.Model.AgentType)!;
        if (agentType != agent.AgentType)
        {
            return Result<AgentDto>.Failure(
                "unprocessable", "agentType cannot be changed.");
        }

        agent.Name = request.Model.Name.Trim();
        agent.Description = request.Model.Description;
        agent.Status = Capitalize(request.Model.Status);
        agent.UpdatedAt = DateTime.UtcNow;
        agent.UpdatedBy = request.UserId;

        var current = agent.CurrentConfigId is null
            ? null
            : await _configs.GetByIdAsync(agent.CurrentConfigId.Value, ct);
        if (ConfigDiffers(current, request.Model))
        {
            var next = await CreateConfigVersionAsync(_configs, agent, current, request.Model, request.UserId, ct);
            agent.CurrentConfigId = next.Id;
        }

        _agents.Update(agent);
        await ReplaceToolGrantsAsync(_toolPermissions, _tools, agent, request.Model.Tools, request.UserId, ct);
        await _agents.SaveChangesAsync(ct);

        // Phase 8 audit completeness (§14.2): agent.updated was never written.
        await _audit.WriteAsync(
            "agent.updated", request.OrganizationId, request.UserId,
            entityType: "Agent", entityId: agent.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                agentType = AgentTypes.ToContractName(agent.AgentType),
                name = agent.Name,
                status = agent.Status,
            }),
            cancellationToken: ct);

        var permissions = await _toolPermissions.ListAsync(p => p.AgentId == agent.Id, 1, 50, cancellationToken: ct);
        var tools = await _tools.ListAsync(null, 1, 50, cancellationToken: ct);
        var config = agent.CurrentConfigId is null
            ? null
            : await _configs.GetByIdAsync(agent.CurrentConfigId.Value, ct);
        return Result<AgentDto>.Success(AgentMapper.ToDto(agent, config, permissions.Items, tools.Items));
    }
}

public sealed class PatchAgentCommandHandler : AgentWriteHandlerBase,
    IRequestHandler<PatchAgentCommand, Result<AgentDto>>
{
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<AgentConfig> _configs;
    private readonly IRepository<ToolPermission> _toolPermissions;
    private readonly IRepository<Tool> _tools;

    private readonly IAuditLogWriter _audit;

    public PatchAgentCommandHandler(
        IRepository<Agent> agents,
        IRepository<AgentConfig> configs,
        IRepository<ToolPermission> toolPermissions,
        IRepository<Tool> tools,
        IAuditLogWriter audit)
    {
        _agents = agents;
        _configs = configs;
        _toolPermissions = toolPermissions;
        _tools = tools;
        _audit = audit;
    }

    public async Task<Result<AgentDto>> Handle(PatchAgentCommand request, CancellationToken ct)
    {
        var agent = await _agents.GetByIdAsync(request.AgentId, ct);
        if (agent is null || agent.OrganizationId != request.OrganizationId)
        {
            return Result<AgentDto>.NotFound("Agent not found.");
        }

        var patch = request.Model;
        if (patch.Status is not null)
        {
            agent.Status = Capitalize(patch.Status);
        }

        agent.UpdatedAt = DateTime.UtcNow;
        agent.UpdatedBy = request.UserId;

        var current = agent.CurrentConfigId is null
            ? null
            : await _configs.GetByIdAsync(agent.CurrentConfigId.Value, ct);
        var (memory, maxIterations, schemaName) = AgentMapper.ParseConfigJson(current);
        var merged = new AgentUpsertModel(
            AgentTypes.ToContractName(agent.AgentType),
            agent.Name,
            agent.Description,
            agent.Status,
            new AgentLlmDto(
                current?.LlmProvider ?? "Ollama",
                patch.LlmModel ?? current?.LlmModel ?? "qwen2.5-coder:7b",
                patch.LlmTemperature ?? current?.Temperature ?? 0.2m,
                patch.LlmMaxTokens ?? current?.MaxTokensPerCall ?? 4096),
            patch.Tools ?? Array.Empty<AgentToolDto>(),
            patch.Memory ?? memory,
            new AgentLimitsDto(
                patch.Limits?.TokenBudget ?? current?.TokenBudgetPerExecution ?? 50000,
                patch.Limits?.TimeoutSeconds ?? current?.TimeoutSeconds ?? 300,
                patch.Limits?.MaxRetries ?? current?.MaxRetries ?? 2,
                patch.Limits?.MaxIterations ?? maxIterations),
            patch.StructuredOutput ?? new AgentStructuredOutputDto(schemaName is not null, schemaName));

        var configTouched = patch.LlmModel is not null || patch.LlmTemperature.HasValue
            || patch.LlmMaxTokens.HasValue || patch.Memory is not null
            || patch.Limits is not null || patch.StructuredOutput is not null;
        if (configTouched && ConfigDiffers(current, merged))
        {
            var next = await CreateConfigVersionAsync(_configs, agent, current, merged, request.UserId, ct);
            agent.CurrentConfigId = next.Id;
        }

        _agents.Update(agent);
        if (patch.Tools is not null)
        {
            await ReplaceToolGrantsAsync(_toolPermissions, _tools, agent, patch.Tools, request.UserId, ct);
        }

        await _agents.SaveChangesAsync(ct);

        // Phase 8 audit completeness (§14.2): agent.updated was never written.
        await _audit.WriteAsync(
            "agent.updated", request.OrganizationId, request.UserId,
            entityType: "Agent", entityId: agent.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                agentType = AgentTypes.ToContractName(agent.AgentType),
                name = agent.Name,
                status = agent.Status,
            }),
            cancellationToken: ct);

        var permissions = await _toolPermissions.ListAsync(p => p.AgentId == agent.Id, 1, 50, cancellationToken: ct);
        var tools = await _tools.ListAsync(null, 1, 50, cancellationToken: ct);
        var config = agent.CurrentConfigId is null
            ? null
            : await _configs.GetByIdAsync(agent.CurrentConfigId.Value, ct);
        return Result<AgentDto>.Success(AgentMapper.ToDto(agent, config, permissions.Items, tools.Items));
    }
}

public sealed class DeleteAgentCommandHandler : IRequestHandler<DeleteAgentCommand, Result>
{
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<ToolPermission> _toolPermissions;
    private readonly IAuditLogWriter _audit;

    public DeleteAgentCommandHandler(
        IRepository<Agent> agents,
        IRepository<Execution> executions,
        IRepository<ToolPermission> toolPermissions,
        IAuditLogWriter audit)
    {
        _agents = agents;
        _executions = executions;
        _toolPermissions = toolPermissions;
        _audit = audit;
    }

    public async Task<Result> Handle(DeleteAgentCommand request, CancellationToken ct)
    {        var agent = await _agents.GetByIdAsync(request.AgentId, ct);
        if (agent is null || agent.OrganizationId != request.OrganizationId)
        {
            return Result.NotFound("Agent not found.");
        }

        var running = await _executions.AnyAsync(
            e => e.OrganizationId == request.OrganizationId
                && e.CurrentAgentId == agent.Id
                && (e.Status == ExecutionStatuses.Running
                    || e.Status == ExecutionStatuses.Paused
                    || e.Status == ExecutionStatuses.WaitingApproval),
            ct);
        if (running)
        {
            return Result.Conflict("Agent has a running execution.");
        }

        agent.IsDeleted = true;
        agent.DeletedAt = DateTime.UtcNow;
        _agents.Update(agent);

        var grants = await _toolPermissions.ListAsync(p => p.AgentId == agent.Id, 1, 50, cancellationToken: ct);
        foreach (var grant in grants.Items)
        {
            grant.IsDeleted = true;
            grant.DeletedAt = DateTime.UtcNow;
            _toolPermissions.Update(grant);
        }

        await _agents.SaveChangesAsync(ct);

        // Phase 8 audit completeness (§14.2): agent.deleted was never written.
        await _audit.WriteAsync(
            "agent.deleted", request.OrganizationId, request.UserId,
            entityType: "Agent", entityId: agent.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                agentType = AgentTypes.ToContractName(agent.AgentType),
                name = agent.Name,
            }),
            cancellationToken: ct);
        return Result.Success();
    }
}
