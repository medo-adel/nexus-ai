using System.Text.Json;
using Nexus.Application.Executions.DTOs;
using Nexus.Domain.Executions;

namespace Nexus.Application.Executions;

/// <summary>Maps Execution (+ steps) to the contract §9.2 DTO (lowercase statuses).</summary>
public static class ExecutionMapper
{
    public static ExecutionDto ToDto(Execution execution, IReadOnlyList<ExecutionStep> steps, bool includeStepOutput = true)
    {
        var stepDtos = steps
            .OrderBy(s => s.StepOrder)
            .Select(s => new ExecutionStepDto(
                StepId: s.StepKey ?? $"step-{s.StepOrder}",
                Name: s.AgentType is null ? s.StepType : $"{s.AgentType}: {s.StepType}",
                AgentId: s.AgentId,
                AgentType: s.AgentType is null ? null : Domain.Agents.AgentTypes.ToContractName(s.AgentType),
                Status: ToContractStepStatus(s.Status),
                Attempt: s.RetryCount + 1,
                StartedAt: s.StartedAt,
                CompletedAt: s.CompletedAt,
                Output: includeStepOutput ? ParseJson(s.OutputJson) : null,
                Error: s.ErrorCode is null
                    ? null
                    : new ExecutionErrorDto(s.ErrorCode, s.ErrorMessage ?? s.ErrorCode, null, s.AgentType is null ? null : Domain.Agents.AgentTypes.ToContractName(s.AgentType), null),
                TokenUsage: new TokenUsageDto(s.PromptTokens, s.CompletionTokens, s.PromptTokens + s.CompletionTokens)))
            .ToList();

        return new ExecutionDto(
            execution.Id,
            execution.OrganizationId,
            execution.WorkflowId,
            execution.WorkflowDefinitionVersion,
            WorkflowName: null,
            execution.TriggeredBy,
            ExecutionStatuses.ToContractName(execution.Status),
            execution.CurrentAgentId,
            execution.CurrentAgentType is null ? null : Domain.Agents.AgentTypes.ToContractName(execution.CurrentAgentType),
            execution.CurrentStep,
            ParseJson(execution.InputJson),
            ParseJson(execution.OutputJson),
            stepDtos,
            new TokenUsageDto(execution.TotalPromptTokens, execution.TotalCompletionTokens, execution.TotalTokens),
            new CostEstimateDto(execution.CostEstimate, execution.Currency, "local-compute"),
            execution.ErrorCode is null
                ? null
                : new ExecutionErrorDto(
                    execution.ErrorCode,
                    execution.ErrorMessage ?? execution.ErrorCode,
                    null,
                    execution.CurrentAgentType is null ? null : Domain.Agents.AgentTypes.ToContractName(execution.CurrentAgentType),
                    null),
            execution.StartedAt,
            execution.CompletedAt,
            execution.CreatedAt,
            execution.UpdatedAt);
    }

    public static string ToContractStepStatus(string status) => status switch
    {
        ExecutionStepStatuses.Pending => "pending",
        ExecutionStepStatuses.Running => "running",
        ExecutionStepStatuses.WaitingApproval => "waiting_approval",
        ExecutionStepStatuses.Completed => "completed",
        ExecutionStepStatuses.Failed => "failed",
        ExecutionStepStatuses.Skipped => "skipped",
        ExecutionStepStatuses.Cancelled => "cancelled",
        _ => status.ToLowerInvariant(),
    };

    /// <summary>Contract (lowercase) status back to the stored PascalCase form; null when unknown.</summary>
    public static string? FromContractStatus(string? contractStatus)
    {
        if (string.IsNullOrWhiteSpace(contractStatus))
        {
            return null;
        }

        return contractStatus.ToLowerInvariant() switch
        {
            "queued" => ExecutionStatuses.Pending,
            "running" => ExecutionStatuses.Running,
            "paused" => ExecutionStatuses.Paused,
            "waiting_approval" => ExecutionStatuses.WaitingApproval,
            "completed" => ExecutionStatuses.Completed,
            "failed" => ExecutionStatuses.Failed,
            "cancelled" => ExecutionStatuses.Cancelled,
            "timed_out" => ExecutionStatuses.TimedOut,
            _ => null,
        };
    }

    public static object? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return json;
        }
    }
}
