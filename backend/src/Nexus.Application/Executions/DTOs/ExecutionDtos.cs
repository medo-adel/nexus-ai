namespace Nexus.Application.Executions.DTOs;

/// <summary>Execution object (contract §9.2). Statuses are the lowercase contract names.</summary>
public sealed record ExecutionDto(
    Guid Id,
    Guid OrganizationId,
    Guid? WorkflowId,
    int? WorkflowVersion,
    string? WorkflowName,
    Guid UserId,
    string Status,
    Guid? CurrentAgentId,
    string? CurrentAgentType,
    string? CurrentStepId,
    object? Input,
    object? Output,
    IReadOnlyList<ExecutionStepDto> Steps,
    TokenUsageDto TokenUsage,
    CostEstimateDto CostEstimate,
    ExecutionErrorDto? Error,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public sealed record ExecutionStepDto(
    string StepId,
    string? Name,
    Guid? AgentId,
    string? AgentType,
    string Status,
    int Attempt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    object? Output,
    ExecutionErrorDto? Error,
    TokenUsageDto? TokenUsage);

public sealed record TokenUsageDto(int PromptTokens, int CompletionTokens, int TotalTokens);

public sealed record CostEstimateDto(decimal Amount, string Currency, string Basis);

public sealed record ExecutionErrorDto(string Code, string Message, string? StepId, string? AgentType, string? Details);

/// <summary>202 response for an accepted execution start (§9.3).</summary>
public sealed record ExecutionAcceptedDto(
    Guid Id,
    Guid OrganizationId,
    Guid? WorkflowId,
    int? WorkflowVersion,
    string Status,
    DateTime CreatedAt);
