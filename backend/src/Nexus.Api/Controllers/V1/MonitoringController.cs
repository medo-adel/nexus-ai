using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Api.Health;
using Nexus.Application.Monitoring.DTOs;
using Nexus.Application.Monitoring.Queries;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>
/// Monitoring and analytics (docs/api/01-rest-api-contracts.md §14).
/// Phase 8 gap-fill: no MonitoringController existed in Phases 3–7, so the
/// §14 endpoints (overview, audit-log, executions/agents stats,
/// authenticated health) were unimplemented and the frontend showed the
/// audit log as unavailable. All endpoints require <c>monitoring.read</c>
/// and are organisation-scoped; the audit log is append-only (no update
/// or delete endpoint). Billing (§15) is NOT implemented here — the
/// pricing model is still undecided, so no billing logic is invented.
/// </summary>
[Route("api/v1/organizations/{organizationId:guid}/monitoring")]
public sealed class MonitoringController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly IConfiguration _configuration;

    public MonitoringController(IMediator mediator, IConfiguration configuration)
    {
        _mediator = mediator;
        _configuration = configuration;
    }

    /// <summary>GET .../monitoring/overview (§14.1). ?from=&amp;to= (ISO 8601); omitted = current calendar month to date.</summary>
    [HttpGet("overview")]
    [Authorize(Policy = PermissionCatalog.MonitoringRead)]
    public async Task<IActionResult> Overview(Guid organizationId, CancellationToken ct)
    {
        var (from, to) = RangeFromQuery();
        var result = await _mediator.Send(new GetMonitoringOverviewQuery(organizationId, from, to), ct);
        return FromResult(result);
    }

    /// <summary>GET .../monitoring/audit-log (§14.2). List envelope (§3.7); filter actorId:/action:/resourceType:/resourceId:; sort default createdAt:desc; ?from=&amp;to= narrow by createdAt.</summary>
    [HttpGet("audit-log")]
    [Authorize(Policy = PermissionCatalog.MonitoringRead)]
    public async Task<IActionResult> AuditLog(Guid organizationId, CancellationToken ct)
    {
        var pagination = PaginationFromQuery();
        Guid.TryParse(FilterValue(pagination.Filter, "actorId"), out var actorId);
        Guid.TryParse(FilterValue(pagination.Filter, "resourceId"), out var resourceId);
        var (from, to) = RangeFromQuery();
        var result = await _mediator.Send(new ListAuditLogQuery(
            organizationId,
            pagination,
            actorId == Guid.Empty ? null : actorId,
            FilterValue(pagination.Filter, "action"),
            FilterValue(pagination.Filter, "resourceType"),
            resourceId == Guid.Empty ? null : resourceId,
            from,
            to), ct);
        return FromResult(result);
    }

    /// <summary>GET .../monitoring/audit-log/{entryId} — one entry, same shape as the list (§14.2 list/get).</summary>
    [HttpGet("audit-log/{entryId:guid}")]
    [Authorize(Policy = PermissionCatalog.MonitoringRead)]
    public async Task<IActionResult> AuditLogEntry(Guid organizationId, Guid entryId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetAuditLogEntryQuery(organizationId, entryId), ct);
        return FromResult(result);
    }

    /// <summary>GET .../monitoring/executions/stats (§14.3). ?from=&amp;to=&amp;groupBy=day|week|agentType|workflowId (default day).</summary>
    [HttpGet("executions/stats")]
    [Authorize(Policy = PermissionCatalog.MonitoringRead)]
    public async Task<IActionResult> ExecutionStats(Guid organizationId, CancellationToken ct)
    {
        var (from, to) = RangeFromQuery();
        var groupBy = Request.Query["groupBy"].FirstOrDefault() ?? "day";
        var result = await _mediator.Send(new GetExecutionStatsQuery(organizationId, from, to, groupBy), ct);
        return FromResult(result);
    }

    /// <summary>GET .../monitoring/agents/stats (§14.4). ?from=&amp;to=.</summary>
    [HttpGet("agents/stats")]
    [Authorize(Policy = PermissionCatalog.MonitoringRead)]
    public async Task<IActionResult> AgentStats(Guid organizationId, CancellationToken ct)
    {
        var (from, to) = RangeFromQuery();
        var result = await _mediator.Send(new GetAgentStatsQuery(organizationId, from, to), ct);
        return FromResult(result);
    }

    /// <summary>
    /// GET .../monitoring/health (§14.5) — authenticated, organisation-scoped
    /// health. Same probes as the unauthenticated /ready endpoint, mapped to
    /// the contract's check names and vocabulary. HTTP 200 even when a check
    /// is degraded/unhealthy: the endpoint reports health, it does not
    /// itself fail.
    /// </summary>
    [HttpGet("health")]
    [Authorize(Policy = PermissionCatalog.MonitoringRead)]
    public async Task<IActionResult> Health(Guid organizationId, CancellationToken ct)
    {
        _ = organizationId;
        var checks = await HealthEndpoints.ProbeAllAsync(_configuration);
        var mapped = new Dictionary<string, string>
        {
            ["sqlServer"] = MapCheck(checks, "sqlserver"),
            ["redis"] = MapCheck(checks, "redis"),
            ["rabbitMq"] = MapCheck(checks, "rabbitmq"),
            ["ollama"] = MapCheck(checks, "ollama"),
            ["qdrant"] = MapCheck(checks, "qdrant"),
            ["aiService"] = MapCheck(checks, "ai-service"),
        };
        var status = mapped.Values.All(v => v == "healthy")
            ? "healthy"
            : mapped.Values.Any(v => v == "degraded")
                ? "degraded"
                : "unhealthy";
        return Ok(new MonitoringHealthDto(status, mapped, DateTime.UtcNow));
    }

    /// <summary>Contract vocabulary has no "unknown": a probe that could not be addressed reports degraded.</summary>
    private static string MapCheck(IReadOnlyList<DependencyCheckResult> checks, string probeName)
    {
        var check = checks.FirstOrDefault(c => c.Name == probeName);
        return check?.Status switch
        {
            "healthy" => "healthy",
            "unhealthy" => "unhealthy",
            _ => "degraded",
        };
    }

    private (DateTime? From, DateTime? To) RangeFromQuery()
    {
        DateTime? from = TryParseDate(Request.Query["from"].FirstOrDefault());
        DateTime? to = TryParseDate(Request.Query["to"].FirstOrDefault());
        return (from, to);
    }

    private static DateTime? TryParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTime.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out var parsed)
            ? parsed
            : null;
    }
}
