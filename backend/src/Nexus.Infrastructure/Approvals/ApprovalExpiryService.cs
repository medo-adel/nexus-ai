using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexus.Application.Approvals;
using Nexus.Application.Messaging;
using Nexus.Domain.Approvals;
using Nexus.Domain.Monitoring;
using Nexus.Domain.Workflows;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Approvals;

/// <summary>
/// Approval expiry sweeper (contract §13: approvals expire 24h after
/// creation; expiry never approves). Every 15 minutes it finds Pending
/// approvals past ExpiresAt, marks them Expired, fails the blocked
/// execution with approval_expired, and publishes approval.expired.
/// The Decide handler also checks expiry eagerly (410) for approvals
/// the sweeper has not reached yet.
/// </summary>
public sealed class ApprovalExpiryService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<ApprovalExpiryService> _logger;

    public ApprovalExpiryService(IServiceProvider services, ILogger<ApprovalExpiryService> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async System.Threading.Tasks.Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ExpireOverdueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Approval expiry sweep failed — will retry on the next cycle.");
            }

            await System.Threading.Tasks.Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }

    private async System.Threading.Tasks.Task ExpireOverdueAsync(CancellationToken ct)
    {
        using var scope = _services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
        var now = DateTime.UtcNow;
        var overdue = await context.Approvals.IgnoreQueryFilters()
            .Where(a => a.Status == ApprovalStatuses.Pending && a.ExpiresAt <= now && !a.IsDeleted)
            .ToListAsync(ct);
        if (overdue.Count == 0)
        {
            return;
        }

        foreach (var approval in overdue)
        {
            var execution = await context.Executions.IgnoreQueryFilters()
                .FirstOrDefaultAsync(e => e.Id == approval.ExecutionId, ct);
            var outcome = OnApprovalExpiredOptions.Cancel;
            if (execution?.WorkflowDefinitionId is not null)
            {
                var definition = await context.WorkflowDefinitions.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(d => d.Id == execution.WorkflowDefinitionId.Value, ct);
                outcome = definition?.OnApprovalExpired ?? OnApprovalExpiredOptions.Cancel;
            }

            var history = ApprovalExpiry.Expire(approval, execution, outcome);
            context.ApprovalHistory.Add(history);

            // Phase 8 audit completeness (§14.2): the sweeper marked the
            // approval Expired and published approval.expired, but wrote no
            // audit row. Actor is null (system) — no user decided this.
            context.AuditLogs.Add(new AuditLog
            {
                OrganizationId = approval.OrganizationId,
                UserId = null,
                EventType = "approval.expired",
                EntityType = "Approval",
                EntityId = approval.Id,
                DetailsJson = JsonSerializer.Serialize(new
                {
                    executionId = approval.ExecutionId,
                    expiredAt = approval.ExpiresAt,
                    outcome = outcome.ToString(),
                }),
            });

            var payload = MessagingEnvelope.BuildEvent(
                "approval.expired", approval.OrganizationId, approval.ExecutionId, null,
                new Dictionary<string, object?>
                {
                    ["approvalId"] = approval.Id.ToString(),
                    ["executionId"] = approval.ExecutionId.ToString(),
                    ["status"] = "expired",
                    ["decision"] = null,
                    ["decidedBy"] = null,
                    ["decidedAt"] = null,
                    ["comment"] = null,
                });
            context.OutboxMessages.Add(new Domain.Messaging.OutboxMessage
            {
                OrganizationId = approval.OrganizationId,
                RoutingKey = "approval.expired",
                Exchange = "nexus.events",
                PayloadJson = payload,
                Status = Domain.Messaging.OutboxStatuses.Pending,
            });
        }

        await context.SaveChangesAsync(ct);
        _logger.LogInformation("Expired {Count} overdue approval(s).", overdue.Count);
    }
}
