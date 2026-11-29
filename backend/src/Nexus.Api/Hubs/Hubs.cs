using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Organizations;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Api.Hubs;

/// <summary>
/// SignalR hubs (docs/api/02-messaging-contracts.md §5).
/// Tenancy comes from the JWT (ICurrentTenant): clients are added to
/// org:{organizationId} automatically, and to approvals:{organizationId}
/// when they hold approvals.decide. Clients join execution groups via
/// join_execution (the server checks the execution belongs to their org).
/// SignalR is a notification channel, never the system of record.
/// </summary>
[Authorize]
public sealed class ExecutionHub : Hub
{
    private readonly ICurrentTenant _tenant;
    private readonly NexusDbContext _context;

    public ExecutionHub(ICurrentTenant tenant, NexusDbContext context)
    {
        _tenant = tenant;
        _context = context;
    }

    public override async Task OnConnectedAsync()
    {
        if (_tenant.OrganizationId is { } orgId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"org:{orgId}");
        }

        await base.OnConnectedAsync();
    }

    public async Task<object> JoinExecution(Guid executionId)
    {
        if (_tenant.OrganizationId is null)
        {
            throw new HubException("execution_not_found");
        }

        var execution = await _context.Executions.FindAsync(executionId);
        if (execution is null || execution.OrganizationId != _tenant.OrganizationId.Value)
        {
            throw new HubException("execution_not_found");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, $"execution:{executionId}");
        return new { joined = true, executionId = executionId.ToString() };
    }

    public async Task<object> LeaveExecution(Guid executionId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"execution:{executionId}");
        return new { left = true, executionId = executionId.ToString() };
    }

    public async Task<object> JoinOrganization()
    {
        if (_tenant.OrganizationId is { } orgId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"org:{orgId}");
            return new { joined = true, organizationId = orgId.ToString() };
        }

        throw new HubException("unauthorized");
    }

    public async Task<object> LeaveOrganization()
    {
        if (_tenant.OrganizationId is { } orgId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"org:{orgId}");
        }

        return new { left = true };
    }
}

[Authorize]
public sealed class ApprovalHub : Hub
{
    private readonly ICurrentTenant _tenant;

    public ApprovalHub(ICurrentTenant tenant)
    {
        _tenant = tenant;
    }

    public override async Task OnConnectedAsync()
    {
        if (_tenant.OrganizationId is { } orgId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"org:{orgId}");
            if (_tenant.HasPermission("approvals.decide"))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, $"approvals:{orgId}");
            }
        }

        await base.OnConnectedAsync();
    }

    public async Task<object> JoinOrganization()
    {
        if (_tenant.OrganizationId is { } orgId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"org:{orgId}");
            return new { joined = true, organizationId = orgId.ToString() };
        }

        throw new HubException("unauthorized");
    }

    public async Task<object> LeaveOrganization()
    {
        if (_tenant.OrganizationId is { } orgId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"org:{orgId}");
        }

        return new { left = true };
    }
}

[Authorize]
public sealed class NotificationHub : Hub
{
    private readonly ICurrentTenant _tenant;

    public NotificationHub(ICurrentTenant tenant)
    {
        _tenant = tenant;
    }

    public override async Task OnConnectedAsync()
    {
        if (_tenant.OrganizationId is { } orgId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"org:{orgId}");
        }

        await base.OnConnectedAsync();
    }
}

/// <summary>
/// Real-time fan-out (IRealtimeNotifier): the event consumer calls this
/// after persisting an event; the hub groups enforce tenancy (§5.2).
/// Registered as a singleton; IHubContext is singleton-safe.
/// </summary>
public sealed class RealtimeNotifier : IRealtimeNotifier
{
    private readonly IHubContext<ExecutionHub> _executions;
    private readonly IHubContext<ApprovalHub> _approvals;
    private readonly IHubContext<NotificationHub> _notifications;

    public RealtimeNotifier(
        IHubContext<ExecutionHub> executions,
        IHubContext<ApprovalHub> approvals,
        IHubContext<NotificationHub> notifications)
    {
        _executions = executions;
        _approvals = approvals;
        _notifications = notifications;
    }

    public async Task ExecutionStatusChangedAsync(Guid organizationId, Guid executionId, string status, string? currentAgentType, CancellationToken ct = default)
    {
        var payload = new
        {
            executionId = executionId.ToString(),
            workflowId = (string?)null,
            status,
            currentAgentType,
            currentStepId = (string?)null,
            updatedAt = DateTime.UtcNow.ToString("o"),
        };
        await _executions.Clients.Group($"execution:{executionId}").SendAsync("execution.status_changed", payload, ct);
        await _executions.Clients.Group($"org:{organizationId}").SendAsync("execution.status_changed", payload, ct);
    }

    public Task StepCompletedAsync(Guid organizationId, Guid executionId, object stepPayload, CancellationToken ct = default) =>
        _executions.Clients.Group($"execution:{executionId}").SendAsync("execution.step_completed", stepPayload, ct);

    public Task StepFailedAsync(Guid organizationId, Guid executionId, object stepPayload, CancellationToken ct = default) =>
        _executions.Clients.Group($"execution:{executionId}").SendAsync("execution.step_failed", stepPayload, ct);

    public async Task ExecutionCompletedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default)
    {
        await _executions.Clients.Group($"execution:{executionId}").SendAsync("execution.completed", payload, ct);
        await _notifications.Clients.Group($"org:{organizationId}").SendAsync("execution.completed", payload, ct);
    }

    public async Task ExecutionFailedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default)
    {
        await _executions.Clients.Group($"execution:{executionId}").SendAsync("execution.failed", payload, ct);
        await _notifications.Clients.Group($"org:{organizationId}").SendAsync("execution.failed", payload, ct);
    }

    public Task ApprovalRequestedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default) =>
        _approvals.Clients.Group($"approvals:{organizationId}").SendAsync("approval.requested", payload, ct);

    public async Task ApprovalDecidedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default)
    {
        await _approvals.Clients.Group($"approvals:{organizationId}").SendAsync("approval.decided", payload, ct);
        await _approvals.Clients.Group($"execution:{executionId}").SendAsync("approval.decided", payload, ct);
    }

    public async Task ApprovalExpiredAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default)
    {
        await _approvals.Clients.Group($"approvals:{organizationId}").SendAsync("approval.expired", payload, ct);
        await _approvals.Clients.Group($"execution:{executionId}").SendAsync("approval.expired", payload, ct);
    }

    /// <summary>
    /// Phase 8 SignalR alignment (messaging contracts §5.4): the contract
    /// names are <c>document.ingestion_completed</c> /
    /// <c>document.ingestion_failed</c>, but the backend only sent
    /// <c>document.status_changed</c> and the frontend subscribes to both.
    /// Emit BOTH names with the same payload — the existing name is kept so
    /// nothing that already listens breaks, and the contract name is added
    /// so contract-conformant clients work. <paramref name="status"/> is
    /// "indexed" or "failed" (see DocumentEventApplier callers).
    /// </summary>
    public async Task DocumentStatusChangedAsync(Guid organizationId, Guid documentId, string status, object payload, CancellationToken ct = default)
    {
        await _notifications.Clients.Group($"org:{organizationId}").SendAsync("document.status_changed", payload, ct);
        var contractEvent = status switch
        {
            "indexed" => "document.ingestion_completed",
            "failed" => "document.ingestion_failed",
            _ => null,
        };
        if (contractEvent is not null)
        {
            await _notifications.Clients.Group($"org:{organizationId}").SendAsync(contractEvent, payload, ct);
        }
    }
}
