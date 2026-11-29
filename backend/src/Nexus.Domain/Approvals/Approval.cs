using Nexus.Domain.Common;

namespace Nexus.Domain.Approvals;

/// <summary>Approval statuses (contract §13.2 + entities §10.1).</summary>
public static class ApprovalStatuses
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string ModificationRequested = "ModificationRequested";
    public const string Expired = "Expired";

    public static string ToContractName(string status) => status switch
    {
        Pending => "pending",
        Approved => "approved",
        Rejected => "rejected",
        ModificationRequested => "changes_requested",
        Expired => "expired",
        _ => status.ToLowerInvariant(),
    };
}

/// <summary>Approval decisions (contract §13.5).</summary>
public static class ApprovalDecisions
{
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string RequestModification = "request_modification";
}

/// <summary>
/// Approval kinds (Phase 6). <c>financial</c> and <c>delete</c> steps
/// require TWO distinct approvers; <c>standard</c> requires one.
/// </summary>
public static class ApprovalKinds
{
    public const string Standard = "standard";
    public const string Financial = "financial";
    public const string Delete = "delete";

    public static readonly IReadOnlyList<string> All = new[] { Standard, Financial, Delete };

    /// <summary>Kinds that require two distinct approvers.</summary>
    public static bool RequiresTwoApprovers(string kind) => kind is Financial or Delete;
}

/// <summary>
/// Human-in-the-loop decision (docs/database/02-entities.md §10.1).
/// Single approver by default (Owner/Admin); expires 24h after creation;
/// expiry never approves — the blocked execution fails with
/// <c>approval_expired</c> (or pauses when a workflow definition says so;
/// Phase 4 has no workflow definitions, so expiry cancels the execution).
/// </summary>
public sealed class Approval : AuditableEntity
{
    /// <summary>24h expiry, per contract §13.</summary>
    public const int ExpiryHours = 24;

    public Guid OrganizationId { get; set; }
    public Guid ExecutionId { get; set; }
    public Guid? TaskId { get; set; }

    /// <summary>
    /// The user / agent context that requested approval. Null means the
    /// execution itself requested it (contract §13.2: "system").
    /// Deviation from entities §10.1 (requested_by NOT NULL): the doc has
    /// no way to represent the contract's "system" requester, so this is
    /// nullable and <see cref="RequestedBy"/> renders "system" when null.
    /// </summary>
    public Guid? RequestedByUserId { get; set; }

    public Guid? RequestedAgentId { get; set; }
    public string? StepId { get; set; }
    public string? StepName { get; set; }
    public string? AgentType { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string? ProposedActionJson { get; set; }
    public string Status { get; set; } = ApprovalStatuses.Pending;
    public string AssignedApproverRole { get; set; } = "Admin";

    /// <summary>
    /// Phase 6: how many DISTINCT approvers must approve before the
    /// approval is granted. 1 by default; 2 for financial / delete steps
    /// (<see cref="ApprovalKind"/>). CHECK (1..2) in the database.
    /// Distinctness is enforced from <see cref="ApprovalHistory"/>: the
    /// same user approving twice never counts twice.
    /// </summary>
    public int RequiredApprovals { get; set; } = 1;

    /// <summary>Phase 6: distinct approvals recorded so far (0..RequiredApprovals).</summary>
    public int ApprovalsReceived { get; set; }

    /// <summary>Phase 6: standard | financial | delete. Drives RequiredApprovals.</summary>
    public string ApprovalKind { get; set; } = ApprovalKinds.Standard;

    /// <summary>True once the quorum is reached (or for single-approver approvals, once approved).</summary>
    public bool HasQuorum => ApprovalsReceived >= RequiredApprovals;
    public Guid? DecidedBy { get; set; }
    public string? Decision { get; set; }
    public string? DecisionComment { get; set; }
    public string? RequestedModification { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? DecidedAt { get; set; }

    /// <summary>Contract §13.2 requestedBy: a user id, or "system".</summary>
    public string RequestedBy => RequestedByUserId?.ToString() ?? "system";

    public bool IsExpired(DateTime? now = null) =>
        Status == ApprovalStatuses.Pending && (now ?? DateTime.UtcNow) >= ExpiresAt;

    public bool IsDecided => Status != ApprovalStatuses.Pending;
}

/// <summary>
/// Append-only audit of every action on an approval (entities §10.2).
/// Actions: Created, Approved, Rejected, ModificationRequested, Expired, Viewed.
/// </summary>
public sealed class ApprovalHistory : BaseEntity
{
    public Guid OrganizationId { get; set; }
    public Guid ApprovalId { get; set; }
    public Guid? ActorId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Approval? Approval { get; set; }
}
