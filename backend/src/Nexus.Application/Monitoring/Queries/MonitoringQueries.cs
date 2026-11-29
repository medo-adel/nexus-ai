using System.Text.Json;
using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Monitoring.DTOs;
using Nexus.Domain.Agents;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Monitoring;

namespace Nexus.Application.Monitoring.Queries;

/// <summary>Audit-log list (contract §14.2). Pagination/filtering/sorting follow §3.7; sort default createdAt:desc.</summary>
public sealed record ListAuditLogQuery(
    Guid OrganizationId,
    PaginationRequest Pagination,
    Guid? ActorIdFilter,
    string? ActionFilter,
    string? ResourceTypeFilter,
    Guid? ResourceIdFilter,
    DateTime? From,
    DateTime? To) : IRequest<Result<PagedResult<AuditLogDto>>>;

/// <summary>One audit-log entry (§14.2 — list/get; the contract defines the list, this get returns the same entry shape).</summary>
public sealed record GetAuditLogEntryQuery(Guid OrganizationId, Guid EntryId)
    : IRequest<Result<AuditLogDto>>;

/// <summary>Monitoring overview (contract §14.1). From/To default to the current calendar month to date.</summary>
public sealed record GetMonitoringOverviewQuery(Guid OrganizationId, DateTime? From, DateTime? To)
    : IRequest<Result<MonitoringOverviewDto>>;

/// <summary>Execution stats (contract §14.3). GroupBy: day | week | agentType | workflowId (default day).</summary>
public sealed record GetExecutionStatsQuery(Guid OrganizationId, DateTime? From, DateTime? To, string GroupBy)
    : IRequest<Result<ExecutionStatsDto>>;

/// <summary>Per-agent stats (contract §14.4).</summary>
public sealed record GetAgentStatsQuery(Guid OrganizationId, DateTime? From, DateTime? To)
    : IRequest<Result<AgentStatsDto>>;

public sealed class ListAuditLogQueryHandler
    : IRequestHandler<ListAuditLogQuery, Result<PagedResult<AuditLogDto>>>
{
    private readonly IRepository<AuditLog> _auditLogs;

    public ListAuditLogQueryHandler(IRepository<AuditLog> auditLogs)
    {
        _auditLogs = auditLogs;
    }

    public async Task<Result<PagedResult<AuditLogDto>>> Handle(ListAuditLogQuery request, CancellationToken ct)
    {
        // The EF Core global query filter already scopes AuditLogs to the
        // tenant; the explicit OrganizationId predicate is defence in depth
        // (and makes the handler correct against repositories without it).
        var ascending = string.Equals(request.Pagination.Sort, "createdAt:asc", StringComparison.OrdinalIgnoreCase);
        var page = await _auditLogs.ListAsync(
            a => a.OrganizationId == request.OrganizationId
                && (request.ActorIdFilter == null || a.UserId == request.ActorIdFilter)
                && (request.ActionFilter == null || a.EventType == request.ActionFilter)
                && (request.ResourceTypeFilter == null || a.EntityType == request.ResourceTypeFilter)
                && (request.ResourceIdFilter == null || a.EntityId == request.ResourceIdFilter)
                && (request.From == null || a.CreatedAt >= request.From)
                && (request.To == null || a.CreatedAt <= request.To),
            request.Pagination.SafePage,
            request.Pagination.SafePageSize,
            orderBy: ascending
                ? q => q.OrderBy(a => a.CreatedAt)
                : q => q.OrderByDescending(a => a.CreatedAt),
            cancellationToken: ct);

        return Result<PagedResult<AuditLogDto>>.Success(new PagedResult<AuditLogDto>
        {
            Items = page.Items.Select(MonitoringMapper.ToDto).ToList(),
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        });
    }
}

public sealed class GetAuditLogEntryQueryHandler
    : IRequestHandler<GetAuditLogEntryQuery, Result<AuditLogDto>>
{
    private readonly IRepository<AuditLog> _auditLogs;

    public GetAuditLogEntryQueryHandler(IRepository<AuditLog> auditLogs)
    {
        _auditLogs = auditLogs;
    }

    public async Task<Result<AuditLogDto>> Handle(GetAuditLogEntryQuery request, CancellationToken ct)
    {
        var entry = await _auditLogs.GetByIdAsync(request.EntryId, ct);
        // 404 for another org's entry exactly as for a missing one (§3.6):
        // existence must not leak across tenants.
        if (entry is null || entry.OrganizationId != request.OrganizationId)
        {
            return Result<AuditLogDto>.NotFound("Audit log entry not found.");
        }

        return Result<AuditLogDto>.Success(MonitoringMapper.ToDto(entry));
    }
}

public sealed class GetMonitoringOverviewQueryHandler
    : IRequestHandler<GetMonitoringOverviewQuery, Result<MonitoringOverviewDto>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<Approval> _approvals;
    private readonly IRepository<KnowledgeDocument> _documents;
    private readonly IRepository<KnowledgeChunk> _chunks;
    private readonly IRepository<Agent> _agents;

    public GetMonitoringOverviewQueryHandler(
        IRepository<Execution> executions,
        IRepository<Approval> approvals,
        IRepository<KnowledgeDocument> documents,
        IRepository<KnowledgeChunk> chunks,
        IRepository<Agent> agents)
    {
        _executions = executions;
        _approvals = approvals;
        _documents = documents;
        _chunks = chunks;
        _agents = agents;
    }

    public async Task<Result<MonitoringOverviewDto>> Handle(GetMonitoringOverviewQuery request, CancellationToken ct)
    {
        var (from, to) = MonitoringMapper.DefaultPeriod(request.From, request.To);
        // Aggregation runs in memory over the org's rows (Query + ToList):
        // correct for a local deployment, and keeps the handlers testable
        // against the LINQ-to-Objects fake repositories; revisit with
        // server-side aggregation if an organisation grows past ~10k
        // executions in one period.
        var executions = _executions.Query()
            .Where(e => e.OrganizationId == request.OrganizationId && e.CreatedAt >= from && e.CreatedAt <= to)
            .ToList();
        var approvals = _approvals.Query()
            .Where(a => a.OrganizationId == request.OrganizationId && a.CreatedAt >= from && a.CreatedAt <= to)
            .ToList();
        var documents = _documents.Query()
            .Where(d => d.OrganizationId == request.OrganizationId)
            .ToList();
        var chunkCount = await _chunks.CountAsync(c => c.OrganizationId == request.OrganizationId, ct);
        var agents = _agents.Query()
            .Where(a => a.OrganizationId == request.OrganizationId)
            .ToList();

        var completed = executions.Count(e => e.Status == ExecutionStatuses.Completed);
        var failed = executions.Count(e => e.Status is ExecutionStatuses.Failed or ExecutionStatuses.TimedOut);
        var cancelled = executions.Count(e => e.Status == ExecutionStatuses.Cancelled);
        var running = executions.Count(e => !ExecutionStatuses.IsTerminal(e.Status));

        return Result<MonitoringOverviewDto>.Success(new MonitoringOverviewDto(
            request.OrganizationId,
            new MonitoringPeriodDto(from, to),
            new MonitoringExecutionsDto(executions.Count, completed, failed, cancelled, running),
            new MonitoringTokenUsageDto(
                executions.Sum(e => (long)e.TotalPromptTokens),
                executions.Sum(e => (long)e.TotalCompletionTokens),
                executions.Sum(e => (long)e.TotalTokens)),
            new MonitoringCostEstimateDto(0m, "USD", "local-compute"),
            new MonitoringApprovalsDto(
                approvals.Count(a => a.Status is ApprovalStatuses.Pending or ApprovalStatuses.ModificationRequested),
                approvals.Count(a => a.Status == ApprovalStatuses.Approved),
                approvals.Count(a => a.Status == ApprovalStatuses.Rejected),
                approvals.Count(a => a.Status == ApprovalStatuses.Expired)),
            new MonitoringKnowledgeDto(
                documents.Count,
                documents.Count(d => d.Status == KnowledgeDocumentStatuses.Ready),
                documents.Count(d => d.Status == KnowledgeDocumentStatuses.Failed),
                chunkCount),
            new MonitoringAgentsDto(
                agents.Count(a => a.Status == AgentStatuses.Active),
                agents.Count(a => a.Status == AgentStatuses.Paused),
                agents.Count(a => a.Status == AgentStatuses.Disabled))));
    }
}

public sealed class GetExecutionStatsQueryHandler
    : IRequestHandler<GetExecutionStatsQuery, Result<ExecutionStatsDto>>
{
    private readonly IRepository<Execution> _executions;

    public GetExecutionStatsQueryHandler(IRepository<Execution> executions)
    {
        _executions = executions;
    }

    public async Task<Result<ExecutionStatsDto>> Handle(GetExecutionStatsQuery request, CancellationToken ct)
    {
        var groupBy = request.GroupBy.ToLowerInvariant() switch
        {
            "week" => "week",
            "agenttype" => "agentType",
            "workflowid" => "workflowId",
            _ => "day",
        };
        var (from, to) = MonitoringMapper.DefaultPeriod(request.From, request.To);
        var executions = _executions.Query()
            .Where(e => e.OrganizationId == request.OrganizationId && e.CreatedAt >= from && e.CreatedAt <= to)
            .ToList();

        var points = executions
            .GroupBy(e => MonitoringMapper.GroupKey(e, groupBy))
            .OrderBy(g => g.Key)
            .Select(g => new ExecutionStatPointDto(
                g.Key,
                g.Count(),
                g.Count(e => e.Status == ExecutionStatuses.Completed),
                g.Count(e => e.Status is ExecutionStatuses.Failed or ExecutionStatuses.TimedOut),
                g.Sum(e => (long)e.TotalTokens),
                MonitoringMapper.AverageDurationSeconds(g)))
            .ToList();

        return Result<ExecutionStatsDto>.Success(new ExecutionStatsDto(groupBy, points));
    }
}

public sealed class GetAgentStatsQueryHandler
    : IRequestHandler<GetAgentStatsQuery, Result<AgentStatsDto>>
{
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<Agent> _agents;

    public GetAgentStatsQueryHandler(IRepository<Execution> executions, IRepository<Agent> agents)
    {
        _executions = executions;
        _agents = agents;
    }

    public async Task<Result<AgentStatsDto>> Handle(GetAgentStatsQuery request, CancellationToken ct)
    {
        var (from, to) = MonitoringMapper.DefaultPeriod(request.From, request.To);
        var executions = _executions.Query()
            .Where(e => e.OrganizationId == request.OrganizationId && e.CreatedAt >= from && e.CreatedAt <= to)
            .ToList();
        var agents = _agents.Query()
            .Where(a => a.OrganizationId == request.OrganizationId)
            .ToList();

        var stats = agents
            .OrderBy(a => a.AgentType)
            .Select(agent =>
            {
                var runs = executions.Where(e =>
                    e.CurrentAgentId == agent.Id
                    || (e.CurrentAgentId is null && e.CurrentAgentType == agent.AgentType)).ToList();
                return new AgentStatDto(
                    agent.Id,
                    AgentTypes.ToContractName(agent.AgentType),
                    runs.Count,
                    runs.Count(e => e.Status == ExecutionStatuses.Completed),
                    runs.Count(e => e.Status is ExecutionStatuses.Failed or ExecutionStatuses.TimedOut),
                    runs.Sum(e => (long)e.TotalTokens),
                    MonitoringMapper.AverageDurationSeconds(runs));
            })
            .ToList();

        return Result<AgentStatsDto>.Success(new AgentStatsDto(stats));
    }
}

/// <summary>Mapping + grouping helpers for the monitoring queries (pure, unit-testable).</summary>
public static class MonitoringMapper
{
    public static AuditLogDto ToDto(AuditLog entry) => new(
        entry.Id,
        entry.OrganizationId,
        entry.UserId,
        entry.UserId.HasValue ? "user" : "system",
        entry.EventType,
        entry.EntityType,
        entry.EntityId,
        ParseDetails(entry.DetailsJson),
        entry.CreatedAt);

    /// <summary>Parses stored DetailsJson; null when empty, the raw string as JSON when unparseable (never throws).</summary>
    public static JsonElement? ParseDetails(string? detailsJson)
    {
        if (string.IsNullOrWhiteSpace(detailsJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(detailsJson);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(detailsJson);
        }
    }

    /// <summary>Default period: current calendar month to date (contract §14.1). Explicit From/To win; a missing From with a given To starts at the month's first day.</summary>
    public static (DateTime From, DateTime To) DefaultPeriod(DateTime? from, DateTime? to)
    {
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return (from ?? monthStart, to ?? now);
    }

    public static string GroupKey(Execution execution, string groupBy) => groupBy switch
    {
        "week" => WeekStart(execution.CreatedAt).ToString("yyyy-MM-dd"),
        "agentType" => string.IsNullOrWhiteSpace(execution.CurrentAgentType)
            ? "unknown"
            : AgentTypes.ToContractName(execution.CurrentAgentType),
        "workflowId" => execution.WorkflowId?.ToString() ?? "adhoc",
        _ => execution.CreatedAt.ToString("yyyy-MM-dd"),
    };

    /// <summary>Monday of the week containing <paramref name="date"/> (UTC).</summary>
    public static DateTime WeekStart(DateTime date)
    {
        var d = date.Date;
        var offset = ((int)d.DayOfWeek + 6) % 7; // Monday = 0
        return d.AddDays(-offset);
    }

    /// <summary>Mean duration in seconds over executions that have both StartedAt and CompletedAt; 0 when none do.</summary>
    public static double AverageDurationSeconds(IEnumerable<Execution> executions)
    {
        var durations = executions
            .Where(e => e.StartedAt.HasValue && e.CompletedAt.HasValue)
            .Select(e => (e.CompletedAt!.Value - e.StartedAt!.Value).TotalSeconds)
            .ToList();
        return durations.Count == 0 ? 0 : durations.Average();
    }
}
