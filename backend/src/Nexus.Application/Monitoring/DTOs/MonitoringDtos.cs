using System.Text.Json;

namespace Nexus.Application.Monitoring.DTOs;

/// <summary>
/// One audit-log entry (docs/api/01-rest-api-contracts.md §14.2).
///
/// The stored row (<see cref="Nexus.Domain.Monitoring.AuditLog"/>) has no
/// <c>ActorType</c> column: it is derived here — a row with a user is
/// <c>user</c>, a row with no user (e.g. the approval-expiry sweeper, the
/// retention purge) is <c>system</c>. <c>Details</c> is the stored
/// <c>DetailsJson</c> parsed back to JSON (null when the row stored none,
/// the raw string when it is not valid JSON — never a throw).
/// </summary>
public sealed record AuditLogDto(
    Guid Id,
    Guid? OrganizationId,
    Guid? ActorId,
    string ActorType,
    string Action,
    string? ResourceType,
    Guid? ResourceId,
    JsonElement? Details,
    DateTime CreatedAt);

/// <summary>Monitoring overview (contract §14.1). Token usage and cost are the same values as on executions (§9.2) — the same source, not a second count.</summary>
public sealed record MonitoringOverviewDto(
    Guid OrganizationId,
    MonitoringPeriodDto Period,
    MonitoringExecutionsDto Executions,
    MonitoringTokenUsageDto TokenUsage,
    MonitoringCostEstimateDto CostEstimate,
    MonitoringApprovalsDto Approvals,
    MonitoringKnowledgeDto Knowledge,
    MonitoringAgentsDto Agents);

public sealed record MonitoringPeriodDto(DateTime From, DateTime To);

/// <summary>
/// Execution counts. <c>Running</c> counts every non-terminal execution
/// (queued, running, paused, waiting_approval) so the parts sum to
/// <c>Total</c>; terminal executions are Completed / Failed / Cancelled /
/// TimedOut (timed-out is reported under Failed).
/// </summary>
public sealed record MonitoringExecutionsDto(int Total, int Completed, int Failed, int Cancelled, int Running);

public sealed record MonitoringTokenUsageDto(long PromptTokens, long CompletionTokens, long TotalTokens);

/// <summary>Cost estimate (contract §9.2): local compute has no per-token price, so the amount is always 0 USD with basis <c>local-compute</c>.</summary>
public sealed record MonitoringCostEstimateDto(decimal Amount, string Currency, string Basis);

/// <summary>Approval counts. An approval in status <c>ModificationRequested</c> counts under Pending: it still awaits a resolution.</summary>
public sealed record MonitoringApprovalsDto(int Pending, int Approved, int Rejected, int Expired);

/// <summary>Knowledge counts. <c>Indexed</c> = documents in status Ready; <c>Failed</c> = status Failed.</summary>
public sealed record MonitoringKnowledgeDto(int Documents, int Indexed, int Failed, int Chunks);

/// <summary>Agent counts by status (Active / Paused / Disabled; Draft agents count under neither — they are not runnable yet).</summary>
public sealed record MonitoringAgentsDto(int Active, int Paused, int Disabled);

/// <summary>Execution stats (contract §14.3).</summary>
public sealed record ExecutionStatsDto(string GroupBy, IReadOnlyList<ExecutionStatPointDto> Points);

public sealed record ExecutionStatPointDto(
    string Key,
    int Executions,
    int Completed,
    int Failed,
    long TotalTokens,
    double AverageDurationSeconds);

/// <summary>Per-agent stats (contract §14.4). Executions with no agent (ad-hoc runs whose agent was never assigned) are not attributed to any agent.</summary>
public sealed record AgentStatsDto(IReadOnlyList<AgentStatDto> Agents);

public sealed record AgentStatDto(
    Guid AgentId,
    string AgentType,
    int Executions,
    int Completed,
    int Failed,
    long TotalTokens,
    double AverageDurationSeconds);

/// <summary>
/// Authenticated, organisation-scoped health (contract §14.5). Same probes
/// as the unauthenticated <c>/ready</c> endpoint, same vocabulary
/// (healthy / degraded / unhealthy); HTTP status is always 200 — the
/// endpoint reports health, it does not itself fail — except when the API
/// cannot answer at all (503). A probe that cannot be addressed reports
/// <c>degraded</c> (the contract has no "unknown" value).
/// </summary>
public sealed record MonitoringHealthDto(
    string Status,
    IReadOnlyDictionary<string, string> Checks,
    DateTime CheckedAt);
