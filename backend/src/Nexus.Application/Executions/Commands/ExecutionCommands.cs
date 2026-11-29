using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Executions.DTOs;
using Nexus.Application.Messaging;
using Nexus.Domain.Executions;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Executions.Commands;

/// <summary>
/// Ad-hoc execution start (Phase 4: no workflow definitions yet — the
/// workflow-based POST .../workflows/{id}/execute arrives in Phase 6).
/// Accepts 202, publishes execution.start to the AI service via RabbitMQ
/// (outbox), never blocks on the LLM.
/// </summary>
public sealed record StartAdhocExecutionCommand(
    Guid OrganizationId,
    string Task,
    JsonElement? Input,
    string? Language,
    string? Priority,
    string? IdempotencyKey = null,
    Guid? UserId = null)
    : IRequest<Result<ExecutionAcceptedDto>>;

public sealed record PauseExecutionCommand(Guid OrganizationId, Guid ExecutionId, Guid? UserId = null)
    : IRequest<Result<ExecutionDto>>;

public sealed record ResumeExecutionCommand(Guid OrganizationId, Guid ExecutionId, Guid? UserId = null)
    : IRequest<Result<ExecutionDto>>;

public sealed record CancelExecutionCommand(Guid OrganizationId, Guid ExecutionId, string? Reason, Guid? UserId = null)
    : IRequest<Result<ExecutionDto>>;

public sealed record RetryExecutionCommand(
    Guid OrganizationId,
    Guid ExecutionId,
    string? IdempotencyKey = null,
    Guid? UserId = null)
    : IRequest<Result<ExecutionAcceptedDto>>;

public sealed class StartAdhocExecutionCommandValidator : AbstractValidator<StartAdhocExecutionCommand>
{
    public StartAdhocExecutionCommandValidator()
    {
        RuleFor(x => x.Task).NotEmpty().MaximumLength(2000);
        RuleFor(x => x.Language).Must(v => v is null or "ar" or "en")
            .WithMessage("Language must be 'ar' or 'en'.");
        RuleFor(x => x.Priority).Must(v => v is null or "low" or "normal" or "high")
            .WithMessage("Priority must be low, normal or high.");
    }
}

public sealed class StartAdhocExecutionCommandHandler
    : IRequestHandler<StartAdhocExecutionCommand, Result<ExecutionAcceptedDto>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<Organization> _organizations;
    private readonly IAgentConfigSnapshotBuilder _snapshotBuilder;
    private readonly IExecutionCommandPublisher _publisher;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAuditLogWriter _audit;

    public StartAdhocExecutionCommandHandler(
        IRepository<Execution> executions,
        IRepository<Organization> organizations,
        IAgentConfigSnapshotBuilder snapshotBuilder,
        IExecutionCommandPublisher publisher,
        IIdempotencyStore idempotency,
        IAuditLogWriter audit)
    {
        _executions = executions;
        _organizations = organizations;
        _snapshotBuilder = snapshotBuilder;
        _publisher = publisher;
        _idempotency = idempotency;
        _audit = audit;
    }

    public async Task<Result<ExecutionAcceptedDto>> Handle(StartAdhocExecutionCommand request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<ExecutionAcceptedDto>.NotFound("Organization not found.");
        }

        var userId = request.UserId ?? Guid.Empty;

        // Idempotency replay (§3.8): same key + same body -> the same execution.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"exec-start:{request.IdempotencyKey}";
        var bodyHash = HashHelper.Sha256Hex($"{request.OrganizationId}|{request.Task}|{request.Language}|{request.Priority}");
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

        var language = request.Language ?? organization.DefaultLanguage ?? "ar";
        var priority = request.Priority ?? "normal";
        var input = BuildInput(request);
        var agentConfigs = await _snapshotBuilder.BuildAsync(request.OrganizationId, ct);

        var execution = new Execution
        {
            OrganizationId = request.OrganizationId,
            TriggeredBy = userId,
            TriggerType = "Manual",
            ClientRequestId = request.IdempotencyKey,
            Status = ExecutionStatuses.Pending,
            InputJson = JsonSerializer.Serialize(input),
            CreatedBy = userId,
        };
        await _executions.AddAsync(execution, ct);

        // Command to the AI service (messaging §3.4 execution.start) + the
        // execution.started event. Both go through the outbox: the relay
        // publishes them; a broker outage never loses the start.
        var commandData = new Dictionary<string, object?>
        {
            ["executionId"] = execution.Id.ToString(),
            ["task"] = request.Task,
            ["input"] = input,
            ["priority"] = priority,
            ["language"] = language,
            ["agentConfigs"] = agentConfigs,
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
            ["workflowId"] = null,
            ["workflowVersion"] = null,
            ["workflowName"] = null,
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
            detailsJson: JsonSerializer.Serialize(new { task = request.Task, priority, language }),
            cancellationToken: ct);

        return Result<ExecutionAcceptedDto>.Success(ToAccepted(execution));
    }

    private static Dictionary<string, object?> BuildInput(StartAdhocExecutionCommand request)
    {
        var input = new Dictionary<string, object?> { ["task"] = request.Task };
        if (request.Input is { ValueKind: JsonValueKind.Object } element)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name != "task")
                {
                    input[property.Name] = property.Value.Clone();
                }
            }
        }

        return input;
    }

    private static ExecutionAcceptedDto ToAccepted(Execution execution) => new(
        execution.Id,
        execution.OrganizationId,
        execution.WorkflowId,
        execution.WorkflowDefinitionVersion,
        ExecutionStatuses.ToContractName(execution.Status),
        execution.CreatedAt);
}

public sealed class PauseExecutionCommandHandler : IRequestHandler<PauseExecutionCommand, Result<ExecutionDto>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<ExecutionStep> _steps;
    private readonly IExecutionCommandPublisher _publisher;

    public PauseExecutionCommandHandler(
        IRepository<Execution> executions,
        IRepository<ExecutionStep> steps,
        IExecutionCommandPublisher publisher)
    {
        _executions = executions;
        _steps = steps;
        _publisher = publisher;
    }

    public async Task<Result<ExecutionDto>> Handle(PauseExecutionCommand request, CancellationToken ct)
    {
        var execution = await LoadAsync(request.OrganizationId, request.ExecutionId, ct);
        if (execution is null)
        {
            return Result<ExecutionDto>.NotFound("Execution not found.");
        }

        if (execution.Status == ExecutionStatuses.Paused)
        {
            return Result<ExecutionDto>.Conflict("Execution is already paused.");
        }

        if (execution.Status == ExecutionStatuses.WaitingApproval)
        {
            return Result<ExecutionDto>.Conflict("Execution is waiting for an approval — decide the approval instead of pausing.");
        }

        if (!execution.TryTransitionTo(ExecutionStatuses.Paused))
        {
            return Result<ExecutionDto>.Conflict($"Execution in status '{ExecutionStatuses.ToContractName(execution.Status)}' cannot be paused.");
        }

        execution.UpdatedAt = DateTime.UtcNow;
        _executions.Update(execution);

        await _publisher.PublishAsync(
            "execution.pause",
            MessagingEnvelope.BuildCommand(
                "execution.pause", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?> { ["executionId"] = execution.Id.ToString() }),
            request.OrganizationId,
            exchange: "nexus.commands",
            ct);
        await _publisher.PublishAsync(
            "execution.paused",
            MessagingEnvelope.BuildEvent(
                "execution.paused", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?> { ["executionId"] = execution.Id.ToString(), ["status"] = "paused" }),
            request.OrganizationId,
            ct: ct);

        await _executions.SaveChangesAsync(ct);
        return Result<ExecutionDto>.Success(await ToDtoAsync(execution, ct));
    }

    private async Task<Execution?> LoadAsync(Guid orgId, Guid id, CancellationToken ct)
    {
        var execution = await _executions.GetByIdAsync(id, ct);
        return execution is null || execution.OrganizationId != orgId ? null : execution;
    }

    private async Task<ExecutionDto> ToDtoAsync(Execution execution, CancellationToken ct)
    {
        var steps = await _steps.ListAsync(s => s.ExecutionId == execution.Id, 1, 200,
            orderBy: q => q.OrderBy(s => s.StepOrder), cancellationToken: ct);
        return ExecutionMapper.ToDto(execution, steps.Items);
    }
}

public sealed class ResumeExecutionCommandHandler : IRequestHandler<ResumeExecutionCommand, Result<ExecutionDto>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<ExecutionStep> _steps;
    private readonly IExecutionCommandPublisher _publisher;

    public ResumeExecutionCommandHandler(
        IRepository<Execution> executions,
        IRepository<ExecutionStep> steps,
        IExecutionCommandPublisher publisher)
    {
        _executions = executions;
        _steps = steps;
        _publisher = publisher;
    }

    public async Task<Result<ExecutionDto>> Handle(ResumeExecutionCommand request, CancellationToken ct)
    {
        var execution = await _executions.GetByIdAsync(request.ExecutionId, ct);
        if (execution is null || execution.OrganizationId != request.OrganizationId)
        {
            return Result<ExecutionDto>.NotFound("Execution not found.");
        }

        if (!execution.TryTransitionTo(ExecutionStatuses.Running))
        {
            return Result<ExecutionDto>.Conflict($"Execution in status '{ExecutionStatuses.ToContractName(execution.Status)}' cannot be resumed.");
        }

        execution.UpdatedAt = DateTime.UtcNow;
        _executions.Update(execution);

        await _publisher.PublishAsync(
            "execution.resume",
            MessagingEnvelope.BuildCommand(
                "execution.resume", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?> { ["executionId"] = execution.Id.ToString() }),
            request.OrganizationId,
            exchange: "nexus.commands",
            ct);
        await _publisher.PublishAsync(
            "execution.resumed",
            MessagingEnvelope.BuildEvent(
                "execution.resumed", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?> { ["executionId"] = execution.Id.ToString(), ["status"] = "running" }),
            request.OrganizationId,
            ct: ct);

        await _executions.SaveChangesAsync(ct);
        var steps = await _steps.ListAsync(s => s.ExecutionId == execution.Id, 1, 200,
            orderBy: q => q.OrderBy(s => s.StepOrder), cancellationToken: ct);
        return Result<ExecutionDto>.Success(ExecutionMapper.ToDto(execution, steps.Items));
    }
}

public sealed class CancelExecutionCommandHandler : IRequestHandler<CancelExecutionCommand, Result<ExecutionDto>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<ExecutionStep> _steps;
    private readonly IExecutionCommandPublisher _publisher;
    private readonly IAiServiceClient _aiService;

    public CancelExecutionCommandHandler(
        IRepository<Execution> executions,
        IRepository<ExecutionStep> steps,
        IExecutionCommandPublisher publisher,
        IAiServiceClient aiService)
    {
        _executions = executions;
        _steps = steps;
        _publisher = publisher;
        _aiService = aiService;
    }

    public async Task<Result<ExecutionDto>> Handle(CancelExecutionCommand request, CancellationToken ct)
    {
        var execution = await _executions.GetByIdAsync(request.ExecutionId, ct);
        if (execution is null || execution.OrganizationId != request.OrganizationId)
        {
            return Result<ExecutionDto>.NotFound("Execution not found.");
        }

        if (!execution.TryTransitionTo(ExecutionStatuses.Cancelled))
        {
            return Result<ExecutionDto>.Conflict($"Execution in status '{ExecutionStatuses.ToContractName(execution.Status)}' cannot be cancelled.");
        }

        execution.UpdatedAt = DateTime.UtcNow;
        _executions.Update(execution);

        await _publisher.PublishAsync(
            "execution.cancel",
            MessagingEnvelope.BuildCommand(
                "execution.cancel", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?>
                {
                    ["executionId"] = execution.Id.ToString(),
                    ["reason"] = request.Reason,
                }),
            request.OrganizationId,
            exchange: "nexus.commands",
            ct);
        await _publisher.PublishAsync(
            "execution.cancelled",
            MessagingEnvelope.BuildEvent(
                "execution.cancelled", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?>
                {
                    ["executionId"] = execution.Id.ToString(),
                    ["status"] = "cancelled",
                    ["reason"] = request.Reason,
                }),
            request.OrganizationId,
            ct: ct);

        await _executions.SaveChangesAsync(ct);

        // Belt-and-braces: the AI service's REST cancel reaches a locally
        // running graph even if the broker is down. A failure here does not
        // fail the cancel — the command is already queued in the outbox.
        _ = await _aiService.CancelExecutionAsync(execution.Id, ct);

        var steps = await _steps.ListAsync(s => s.ExecutionId == execution.Id, 1, 200,
            orderBy: q => q.OrderBy(s => s.StepOrder), cancellationToken: ct);
        return Result<ExecutionDto>.Success(ExecutionMapper.ToDto(execution, steps.Items));
    }
}

public sealed class RetryExecutionCommandHandler : IRequestHandler<RetryExecutionCommand, Result<ExecutionAcceptedDto>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IExecutionCommandPublisher _publisher;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAiServiceClient _aiService;
    private readonly IAuditLogWriter _audit;

    public RetryExecutionCommandHandler(
        IRepository<Execution> executions,
        IExecutionCommandPublisher publisher,
        IIdempotencyStore idempotency,
        IAiServiceClient aiService,
        IAuditLogWriter audit)
    {
        _executions = executions;
        _publisher = publisher;
        _idempotency = idempotency;
        _aiService = aiService;
        _audit = audit;
    }

    public async Task<Result<ExecutionAcceptedDto>> Handle(RetryExecutionCommand request, CancellationToken ct)
    {
        var execution = await _executions.GetByIdAsync(request.ExecutionId, ct);
        if (execution is null || execution.OrganizationId != request.OrganizationId)
        {
            return Result<ExecutionAcceptedDto>.NotFound("Execution not found.");
        }

        // Idempotency replay (§9.9): same key replays the same retry.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"exec-retry:{request.IdempotencyKey}";
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null && existing.ResourceId == execution.Id)
            {
                return Result<ExecutionAcceptedDto>.Success(ToAccepted(execution));
            }

            if (existing is not null)
            {
                return Result<ExecutionAcceptedDto>.Failure(
                    "idempotency_conflict", "The same Idempotency-Key was used with a different request body.");
            }
        }

        if (execution.Status != ExecutionStatuses.Failed)
        {
            return Result<ExecutionAcceptedDto>.Conflict("Only failed executions may be retried.");
        }

        var task = ExtractTask(execution.InputJson);
        execution.Status = ExecutionStatuses.Pending;
        execution.ErrorCode = null;
        execution.ErrorMessage = null;
        execution.CompletedAt = null;
        execution.UpdatedAt = DateTime.UtcNow;
        _executions.Update(execution);

        await _publisher.PublishAsync(
            "execution.retry",
            MessagingEnvelope.BuildCommand(
                "execution.retry", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?> { ["executionId"] = execution.Id.ToString() }),
            request.OrganizationId,
            exchange: "nexus.commands",
            ct);
        await _publisher.PublishAsync(
            "execution.retried",
            MessagingEnvelope.BuildEvent(
                "execution.retried", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?> { ["executionId"] = execution.Id.ToString(), ["status"] = "queued" }),
            request.OrganizationId,
            ct: ct);

        await _executions.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(execution.Id.ToString(), execution.Id), ct);
        }

        // Phase 6 (ADR-012): retry resumes from the LAST CHECKPOINT (the
        // failed step) via the AI service REST API — completed steps are
        // not re-run and recorded side-effect outcomes replay instead of
        // re-executing. The execution.retry command is still published:
        // the AI consumer runs the same checkpoint retry, so a broker
        // delivery covers the case where the REST call below failed.
        // Only when the checkpoint retry reports false (no checkpoint,
        // AI service unreachable) do we fall back to re-issuing the run
        // from the start — and the audit log says so.
        var checkpointRetried = await _aiService.RetryFromCheckpointAsync(execution.Id, ct);
        var retryFrom = checkpointRetried ? "checkpoint" : "start";
        var fallbackReason = "Checkpoint retry unavailable; re-issued from the start.";
        if (!checkpointRetried)
        {
            // The REST retry can also report false because the outbox
            // command above already resumed the run (the AI record is
            // running now) — check before falling back to a from-start
            // re-issue, which would restart completed steps.
            var status = await _aiService.GetExecutionStatusAsync(execution.Id, ct);
            if (status?.Status is "running" or "waiting_approval" or "paused")
            {
                retryFrom = "checkpoint";
                fallbackReason = "Resumed from the last checkpoint via the execution.retry command.";
            }
            else
            {
                _ = await _aiService.StartExecutionAsync(
                    execution.Id, request.OrganizationId, execution.TriggeredBy, task,
                    language: "ar", inputJson: execution.InputJson, ct: ct);
            }
        }

        await _audit.WriteAsync(
            "execution.retried", request.OrganizationId, request.UserId,
            entityType: "Execution", entityId: execution.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                retryFrom,
                reason = retryFrom == "checkpoint"
                    ? "Resumed from the last checkpoint (ADR-012)."
                    : fallbackReason,
            }),
            cancellationToken: ct);

        return Result<ExecutionAcceptedDto>.Success(ToAccepted(execution));
    }

    private static string ExtractTask(string? inputJson)
    {
        if (string.IsNullOrWhiteSpace(inputJson))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(inputJson);
            if (doc.RootElement.TryGetProperty("task", out var task) && task.ValueKind == JsonValueKind.String)
            {
                return task.GetString() ?? string.Empty;
            }
        }
        catch (JsonException)
        {
        }

        return string.Empty;
    }

    private static ExecutionAcceptedDto ToAccepted(Execution execution) => new(
        execution.Id,
        execution.OrganizationId,
        execution.WorkflowId,
        execution.WorkflowDefinitionVersion,
        ExecutionStatuses.ToContractName(execution.Status),
        execution.CreatedAt);
}
