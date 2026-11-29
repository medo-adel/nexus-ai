using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;
using Nexus.Domain.Workflows;

namespace Nexus.Application.Approvals;

/// <summary>
/// Shared expiry logic (contract §13: expiry never approves).
/// Used by the Decide handler (eager 410 check) and the expiry sweeper.
/// The outcome comes from the execution's workflow definition
/// (<c>on_approval_expired</c>): Cancel (default, Phase 4 behaviour —
/// the execution fails with approval_expired) or Pause (the execution
/// is paused; the approval is gone, so resuming a Pause-expired
/// execution is NOT supported in Phase 6 — cancel it or start fresh).
/// </summary>
public static class ApprovalExpiry
{
    public static ApprovalHistory Expire(
        Approval approval, Execution? execution, string onApprovalExpired = OnApprovalExpiredOptions.Cancel)
    {
        approval.Status = ApprovalStatuses.Expired;
        approval.DecidedAt = DateTime.UtcNow;
        approval.UpdatedAt = DateTime.UtcNow;
        if (execution is not null)
        {
            if (onApprovalExpired == OnApprovalExpiredOptions.Pause)
            {
                execution.TryTransitionTo(ExecutionStatuses.Paused);
            }
            else
            {
                execution.MarkFailed(
                    "approval_expired",
                    "The approval expired after 24 hours with no decision.");
            }
        }

        return new ApprovalHistory
        {
            OrganizationId = approval.OrganizationId,
            ApprovalId = approval.Id,
            ActorId = null,
            Action = "Expired",
            Comment = onApprovalExpired == OnApprovalExpiredOptions.Pause
                ? "Approval expired after 24 hours with no decision; execution paused."
                : "Approval expired after 24 hours with no decision.",
        };
    }

    /// <summary>Resolves the expiry outcome for an execution from its workflow definition.</summary>
    public static async Task<string> OutcomeForAsync(
        IRepository<WorkflowDefinition> definitions, Execution? execution, CancellationToken ct)
    {
        if (execution?.WorkflowDefinitionId is null)
        {
            return OnApprovalExpiredOptions.Cancel;
        }

        var definition = await definitions.GetByIdAsync(execution.WorkflowDefinitionId.Value, ct);
        return definition?.OnApprovalExpired ?? OnApprovalExpiredOptions.Cancel;
    }
}
