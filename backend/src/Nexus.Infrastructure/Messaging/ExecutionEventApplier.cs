using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Approvals;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Agents;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;
using Nexus.Domain.Memory;
using Nexus.Domain.Monitoring;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Messaging;

/// <summary>
/// Applies AI-service events to SQL Server (messaging contracts §2.2,
/// queues nexus.api.execution-events + nexus.api.approval-events).
/// Runs in a background scope with NO tenant (IgnoreQueryFilters +
/// explicit OrganizationId predicates from the envelope — the envelope
/// org is never trusted alone: the row must exist under that org).
/// All writes are idempotent (§7.2): steps are upserted by
/// (executionId, stepKey), token usage is SET from absolute values,
/// status transitions only move forward (terminal wins), and an approval
/// decision is recorded once.
/// </summary>
public sealed class ExecutionEventApplier
{
    private readonly NexusDbContext _context;
    private readonly IRealtimeNotifier _notifier;
    private readonly ILogger<ExecutionEventApplier> _logger;

    public ExecutionEventApplier(
        NexusDbContext context,
        IRealtimeNotifier notifier,
        ILogger<ExecutionEventApplier> logger)
    {
        _context = context;
        _notifier = notifier;
        _logger = logger;
    }

    /// <summary>Applies one decoded envelope. Returns false when the event is ignored (unknown org/execution).</summary>
    public async Task<bool> ApplyAsync(JsonElement envelope, CancellationToken ct)
    {
        var eventType = GetString(envelope, "eventType") ?? string.Empty;
        var eventId = GetString(envelope, "eventId") ?? string.Empty;
        if (!Guid.TryParse(GetString(envelope, "organizationId"), out var organizationId))
        {
            _logger.LogWarning("Event {EventId} ({EventType}) has no organizationId — dropped.", eventId, eventType);
            return false;
        }

        if (!envelope.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            _logger.LogWarning("Event {EventId} ({EventType}) has no data object — dropped.", eventId, eventType);
            return false;
        }

        Guid.TryParse(GetString(envelope, "executionId"), out var executionId);
        var handled = eventType switch
        {
            "execution.started" => await ApplyExecutionStartedAsync(organizationId, executionId, data, ct),
            "execution.step.started" => await ApplyStepAsync(organizationId, executionId, data, "Running", ct),
            "execution.step.completed" => await ApplyStepAsync(organizationId, executionId, data, "Completed", ct),
            "execution.step.failed" => await ApplyStepAsync(organizationId, executionId, data, "Failed", ct),
            "execution.completed" => await ApplyTerminalAsync(organizationId, executionId, data, ExecutionStatuses.Completed, ct),
            "execution.failed" => await ApplyTerminalAsync(organizationId, executionId, data, ExecutionStatuses.Failed, ct),
            "execution.cancelled" => await ApplyTerminalAsync(organizationId, executionId, data, ExecutionStatuses.Cancelled, ct),
            "execution.timed_out" => await ApplyTerminalAsync(organizationId, executionId, data, ExecutionStatuses.TimedOut, ct),
            "execution.paused" => await ApplyPausedAsync(organizationId, executionId, ct),
            "execution.resumed" => await ApplyResumedAsync(organizationId, executionId, ct),
            "approval.requested" => await ApplyApprovalRequestedAsync(organizationId, data, ct),
            "approval.approved" => await ApplyApprovalDecidedAsync(organizationId, data, ApprovalStatuses.Approved, "Approved", ct),
            "approval.rejected" => await ApplyApprovalDecidedAsync(organizationId, data, ApprovalStatuses.Rejected, "Rejected", ct),
            "approval.modification_requested" => await ApplyApprovalDecidedAsync(organizationId, data, ApprovalStatuses.ModificationRequested, "ModificationRequested", ct),
            "approval.expired" => await ApplyApprovalDecidedAsync(organizationId, data, ApprovalStatuses.Expired, "Expired", ct),
            "agent.failed" => true, // Logged by the consumer; no execution state change in v1.
            _ => false,
        };

        if (handled)
        {
            await _context.SaveChangesAsync(ct);
        }

        return handled;
    }

    private async Task<bool> ApplyExecutionStartedAsync(Guid orgId, Guid executionId, JsonElement data, CancellationToken ct)
    {
        var execution = await FindExecutionAsync(orgId, executionId, ct);
        if (execution is null)
        {
            return false;
        }

        if (execution.Status == ExecutionStatuses.Pending)
        {
            execution.Status = ExecutionStatuses.Running;
            execution.StartedAt ??= DateTime.UtcNow;
            execution.UpdatedAt = DateTime.UtcNow;
        }

        await _notifier.ExecutionStatusChangedAsync(orgId, executionId, ExecutionStatuses.ToContractName(execution.Status), execution.CurrentAgentType, ct);
        _ = data;
        return true;
    }

    private async Task<bool> ApplyStepAsync(Guid orgId, Guid executionId, JsonElement data, string status, CancellationToken ct)
    {
        var execution = await FindExecutionAsync(orgId, executionId, ct);
        if (execution is null)
        {
            return false;
        }

        var stepKey = GetString(data, "stepId");
        var agentType = AgentTypes.FromContractName(GetString(data, "agentType"));
        var agent = agentType is null
            ? null
            : await _context.Agents.IgnoreQueryFilters()
                .FirstOrDefaultAsync(a => a.OrganizationId == orgId && a.AgentType == agentType && !a.IsDeleted, ct);

        ExecutionStep? step = null;
        if (stepKey is not null)
        {
            step = await _context.ExecutionSteps.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.ExecutionId == executionId && s.StepKey == stepKey, ct);
        }

        if (step is null)
        {
            var maxOrder = await _context.ExecutionSteps.IgnoreQueryFilters()
                .Where(s => s.ExecutionId == executionId)
                .MaxAsync(s => (int?)s.StepOrder, ct) ?? 0;
            step = new ExecutionStep
            {
                OrganizationId = orgId,
                ExecutionId = executionId,
                StepOrder = maxOrder + 1,
                StepKey = stepKey,
            };
            _context.ExecutionSteps.Add(step);
        }

        // A completed step is never overwritten by an older event for the
        // same step (§7.2): only move forward.
        if (step.Status == ExecutionStepStatuses.Completed && status != ExecutionStepStatuses.Completed)
        {
            return true;
        }

        step.AgentId = agent?.Id ?? step.AgentId;
        step.AgentConfigId = agent?.CurrentConfigId ?? step.AgentConfigId;
        step.AgentType = agentType ?? step.AgentType;
        step.StepType = GetString(data, "tool") is not null ? "ToolCall" : "LlmCall";
        step.ToolCode = GetString(data, "tool") ?? step.ToolCode;
        step.Status = status;
        if (GetString(data, "startedAt") is { } started && DateTime.TryParse(started, out var startedAt))
        {
            step.StartedAt = startedAt;
        }

        if (status is "Completed" or "Failed")
        {
            step.CompletedAt = DateTime.UtcNow;
            if (data.TryGetProperty("output", out var output))
            {
                step.OutputJson = output.GetRawText();
            }

            if (data.TryGetProperty("tokenUsage", out var tokens))
            {
                step.PromptTokens = GetInt(tokens, "promptTokens");
                step.CompletionTokens = GetInt(tokens, "completionTokens");
            }

            if (data.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                step.ErrorCode = GetString(error, "code");
                step.ErrorMessage = GetString(error, "message");
            }
        }

        execution.CurrentAgentId = agent?.Id ?? execution.CurrentAgentId;
        execution.CurrentAgentType = agentType ?? execution.CurrentAgentType;
        execution.UpdatedAt = DateTime.UtcNow;

        if (status == "Completed")
        {
            await _notifier.StepCompletedAsync(orgId, executionId, data, ct);
        }
        else if (status == "Failed")
        {
            await _notifier.StepFailedAsync(orgId, executionId, data, ct);
        }

        return true;
    }

    private async Task<bool> ApplyTerminalAsync(Guid orgId, Guid executionId, JsonElement data, string target, CancellationToken ct)
    {
        var execution = await FindExecutionAsync(orgId, executionId, ct);
        if (execution is null)
        {
            return false;
        }

        // Terminal wins (§7.2): any non-terminal state moves to the
        // terminal event status; an already-terminal execution is untouched.
        if (ExecutionStatuses.IsTerminal(execution.Status))
        {
            return true;
        }

        execution.Status = target;
        execution.CompletedAt = DateTime.UtcNow;
        execution.UpdatedAt = DateTime.UtcNow;
        if (data.TryGetProperty("output", out var output) && output.ValueKind != JsonValueKind.Null)
        {
            execution.OutputJson = output.GetRawText();
        }

        if (target == ExecutionStatuses.Completed && data.TryGetProperty("output", out var completedOutput)
            && completedOutput.ValueKind == JsonValueKind.Object)
        {
            // Phase 5: a completed knowledge answer (report dict from the
            // Documentation agent) is appended to its conversation as the
            // assistant message, with citations — so the conversation
            // history shows the answer, not just the question.
            await AppendKnowledgeAnswerAsync(orgId, execution, completedOutput, ct);
        }

        if (data.TryGetProperty("tokenUsage", out var tokens))
        {
            execution.ApplyTokenUsage(GetInt(tokens, "promptTokens"), GetInt(tokens, "completionTokens"));
        }

        if (data.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            execution.ErrorCode = GetString(error, "code");
            execution.ErrorMessage = GetString(error, "message");
        }

        // Phase 8 audit completeness (§14.2): execution.completed / .failed /
        // .cancelled were never written — terminal state arrives via events,
        // not via a REST handler, so the applier is the only writer. A
        // timed-out execution audits as execution.failed (the contract has
        // no timed_out action) with the reason in details.
        var auditAction = target switch
        {
            ExecutionStatuses.Completed => "execution.completed",
            ExecutionStatuses.Cancelled => "execution.cancelled",
            _ => "execution.failed",
        };
        _context.AuditLogs.Add(new AuditLog
        {
            OrganizationId = orgId,
            UserId = null, // System: the AI service completed/failed the run.
            EventType = auditAction,
            EntityType = "Execution",
            EntityId = executionId,
            DetailsJson = JsonSerializer.Serialize(new
            {
                status = ExecutionStatuses.ToContractName(target),
                reason = target == ExecutionStatuses.TimedOut ? "timed_out" : null,
                totalTokens = execution.TotalTokens,
                errorCode = execution.ErrorCode,
            }),
        });

        if (target == ExecutionStatuses.Completed)
        {
            await _notifier.ExecutionCompletedAsync(orgId, executionId, data, ct);
        }
        else
        {
            await _notifier.ExecutionFailedAsync(orgId, executionId, data, ct);
        }

        await _notifier.ExecutionStatusChangedAsync(orgId, executionId, ExecutionStatuses.ToContractName(target), execution.CurrentAgentType, ct);
        return true;
    }

    private async Task<bool> ApplyPausedAsync(Guid orgId, Guid executionId, CancellationToken ct)
    {
        var execution = await FindExecutionAsync(orgId, executionId, ct);
        if (execution is null)
        {
            return false;
        }

        if (execution.Status is ExecutionStatuses.Running or ExecutionStatuses.Pending)
        {
            execution.Status = ExecutionStatuses.Paused;
            execution.UpdatedAt = DateTime.UtcNow;
            await _notifier.ExecutionStatusChangedAsync(orgId, executionId, "paused", execution.CurrentAgentType, ct);
        }

        return true;
    }

    private async Task<bool> ApplyResumedAsync(Guid orgId, Guid executionId, CancellationToken ct)
    {
        var execution = await FindExecutionAsync(orgId, executionId, ct);
        if (execution is null)
        {
            return false;
        }

        if (execution.Status == ExecutionStatuses.Paused)
        {
            execution.Status = ExecutionStatuses.Running;
            execution.UpdatedAt = DateTime.UtcNow;
            await _notifier.ExecutionStatusChangedAsync(orgId, executionId, "running", execution.CurrentAgentType, ct);
        }

        return true;
    }

    private async Task<bool> ApplyApprovalRequestedAsync(Guid orgId, JsonElement data, CancellationToken ct)
    {
        if (!Guid.TryParse(GetString(data, "approvalId"), out var approvalId)
            || !Guid.TryParse(GetString(data, "executionId"), out var executionId))
        {
            return false;
        }

        var existing = await _context.Approvals.IgnoreQueryFilters()
            .FirstOrDefaultAsync(a => a.Id == approvalId, ct);
        if (existing is not null)
        {
            return true; // Duplicate delivery: already recorded.
        }

        var execution = await FindExecutionAsync(orgId, executionId, ct);
        if (execution is null)
        {
            return false;
        }

        var agentType = AgentTypes.FromContractName(GetString(data, "agentType"));
        var agent = agentType is null
            ? null
            : await _context.Agents.IgnoreQueryFilters()
                .FirstOrDefaultAsync(a => a.OrganizationId == orgId && a.AgentType == agentType && !a.IsDeleted, ct);

        string? summary = null;
        string? proposedAction = null;
        if (data.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object)
        {
            summary = GetString(payload, "summary");
            proposedAction = payload.GetRawText();
        }

        var expiresAt = DateTime.UtcNow.AddHours(Approval.ExpiryHours);
        if (GetString(data, "expiresAt") is { } expires && DateTime.TryParse(expires, out var parsed))
        {
            expiresAt = parsed;
        }

        var approval = new Approval
        {
            Id = approvalId,
            OrganizationId = orgId,
            ExecutionId = executionId,
            RequestedByUserId = Guid.TryParse(GetString(data, "requestedBy"), out var requestedBy) ? requestedBy : null,
            RequestedAgentId = agent?.Id,
            StepId = GetString(data, "stepId"),
            StepName = GetString(data, "stepName"),
            AgentType = agentType,
            Title = GetString(data, "stepName") ?? "Approval required",
            Summary = summary ?? "Approval required.",
            ProposedActionJson = proposedAction,
            Status = ApprovalStatuses.Pending,
            AssignedApproverRole = "Admin",
            // Phase 6: the AI service publishes requiredApprovals (2 for
            // financial/delete steps) + approvalKind; default 1/standard.
            RequiredApprovals = data.TryGetProperty("requiredApprovals", out var required)
                && required.ValueKind == JsonValueKind.Number
                ? Math.Clamp(required.GetInt32(), 1, 2)
                : 1,
            ApprovalKind = GetString(data, "approvalKind") is { } kind
                && Nexus.Domain.Approvals.ApprovalKinds.All.Contains(kind)
                ? kind
                : Nexus.Domain.Approvals.ApprovalKinds.Standard,
            ExpiresAt = expiresAt,
        };
        _context.Approvals.Add(approval);
        _context.ApprovalHistory.Add(new ApprovalHistory
        {
            OrganizationId = orgId,
            ApprovalId = approvalId,
            ActorId = null,
            Action = "Created",
            Comment = summary,
        });

        // Phase 8 audit completeness (§14.2): approval.requested was never
        // written — the approval row is created here, so the applier is the
        // only writer. Actor is the requesting user, or system when null.
        _context.AuditLogs.Add(new AuditLog
        {
            OrganizationId = orgId,
            UserId = approval.RequestedByUserId,
            EventType = "approval.requested",
            EntityType = "Approval",
            EntityId = approvalId,
            DetailsJson = JsonSerializer.Serialize(new
            {
                executionId = approval.ExecutionId,
                stepName = approval.StepName,
                requiredApprovals = approval.RequiredApprovals,
                approvalKind = approval.ApprovalKind,
            }),
        });

        if (execution.Status != ExecutionStatuses.WaitingApproval)
        {
            execution.Status = ExecutionStatuses.WaitingApproval;
            execution.UpdatedAt = DateTime.UtcNow;
        }

        await _notifier.ApprovalRequestedAsync(orgId, executionId, data, ct);
        await _notifier.ExecutionStatusChangedAsync(orgId, executionId, "waiting_approval", execution.CurrentAgentType, ct);
        return true;
    }

    private async Task<bool> ApplyApprovalDecidedAsync(
        Guid orgId, JsonElement data, string status, string action, CancellationToken ct)
    {
        if (!Guid.TryParse(GetString(data, "approvalId"), out var approvalId))
        {
            return false;
        }

        var approval = await _context.Approvals.IgnoreQueryFilters()
            .FirstOrDefaultAsync(a => a.Id == approvalId && a.OrganizationId == orgId, ct);
        if (approval is null || approval.IsDecided)
        {
            return true; // Already decided (usually by the REST handler) — no-op.
        }

        approval.Status = status;
        approval.Decision = GetString(data, "decision");
        approval.DecisionComment = GetString(data, "comment");
        approval.DecidedAt = DateTime.UtcNow;
        approval.UpdatedAt = DateTime.UtcNow;
        if (Guid.TryParse(GetString(data, "decidedBy"), out var decidedBy))
        {
            approval.DecidedBy = decidedBy;
        }

        _context.ApprovalHistory.Add(new ApprovalHistory
        {
            OrganizationId = orgId,
            ApprovalId = approvalId,
            ActorId = approval.DecidedBy,
            Action = action,
            Comment = approval.DecisionComment,
        });

        // Phase 8 audit completeness (§14.2): this branch runs only when
        // the approval was NOT already decided (see the IsDecided guard
        // above), i.e. the decision arrived via an event, not via the REST
        // decide handler — so this is the only audit writer for it.
        var decidedAction = status switch
        {
            ApprovalStatuses.Approved => "approval.approved",
            ApprovalStatuses.Rejected => "approval.rejected",
            ApprovalStatuses.ModificationRequested => "approval.modification_requested",
            _ => "approval.expired",
        };
        _context.AuditLogs.Add(new AuditLog
        {
            OrganizationId = orgId,
            UserId = approval.DecidedBy,
            EventType = decidedAction,
            EntityType = "Approval",
            EntityId = approvalId,
            DetailsJson = JsonSerializer.Serialize(new
            {
                decision = approval.Decision,
                executionId = approval.ExecutionId,
            }),
        });

        if (status == ApprovalStatuses.Expired)
        {
            await _notifier.ApprovalExpiredAsync(orgId, approval.ExecutionId, data, ct);
        }
        else
        {
            await _notifier.ApprovalDecidedAsync(orgId, approval.ExecutionId, data, ct);
        }

        return true;
    }

    /// <summary>
    /// Phase 5: appends a completed knowledge answer to its conversation.
    /// Idempotent by ExecutionId — a redelivered completed event never
    /// appends the answer twice. No-ops when the execution was not a
    /// knowledge ask (no conversationId in the input, or no answer in
    /// the output).
    /// </summary>
    private async Task AppendKnowledgeAnswerAsync(Guid orgId, Execution execution, JsonElement output, CancellationToken ct)
    {
        var answer = GetString(output, "answer");
        if (string.IsNullOrWhiteSpace(answer))
        {
            return;
        }

        Guid? conversationId = null;
        if (!string.IsNullOrWhiteSpace(execution.InputJson))
        {
            try
            {
                using var input = JsonDocument.Parse(execution.InputJson);
                if (input.RootElement.ValueKind == JsonValueKind.Object
                    && input.RootElement.TryGetProperty("conversationId", out var cid)
                    && Guid.TryParse(cid.GetString(), out var parsed))
                {
                    conversationId = parsed;
                }
            }
            catch (JsonException)
            {
                return;
            }
        }

        if (conversationId is null)
        {
            return;
        }

        var conversation = await _context.Conversations.IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == conversationId.Value && c.OrganizationId == orgId && !c.IsDeleted, ct);
        if (conversation is null)
        {
            return;
        }

        var alreadyAppended = await _context.ConversationMessages.IgnoreQueryFilters()
            .AnyAsync(m => m.ExecutionId == execution.Id, ct);
        if (alreadyAppended)
        {
            return;
        }

        string? citationsJson = null;
        if (output.TryGetProperty("citations", out var citations) && citations.ValueKind == JsonValueKind.Array)
        {
            citationsJson = citations.GetRawText();
        }

        await _context.ConversationMessages.AddAsync(new ConversationMessage
        {
            OrganizationId = orgId,
            ConversationId = conversation.Id,
            Role = "assistant", // CHECK constraint: user | assistant | system
            Content = answer,
            ExecutionId = execution.Id,
            CitationsJson = citationsJson,
            CreatedAt = DateTime.UtcNow,
        }, ct);
        conversation.UpdatedAt = DateTime.UtcNow;
    }

    private async Task<Execution?> FindExecutionAsync(Guid orgId, Guid executionId, CancellationToken ct)
    {
        return await _context.Executions.IgnoreQueryFilters()
            .FirstOrDefaultAsync(e => e.Id == executionId && e.OrganizationId == orgId && !e.IsDeleted, ct);
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int GetInt(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Number)
        {
            return value.GetInt32();
        }

        return 0;
    }
}
