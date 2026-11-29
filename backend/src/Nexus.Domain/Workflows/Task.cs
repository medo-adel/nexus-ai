using Nexus.Domain.Common;

namespace Nexus.Domain.Workflows;

/// <summary>
/// Task statuses (entities §8.1). The REST contract (§12.1) lists only
/// open | in_progress | completed | cancelled; <c>WaitingApproval</c>
/// is the entities-doc status for a task an agent created that is
/// waiting on a human decision, and is a valid stored status here.
/// </summary>
public static class TaskStatuses
{
    public const string Open = "Open";
    public const string InProgress = "InProgress";
    public const string WaitingApproval = "WaitingApproval";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Open, InProgress, WaitingApproval, Completed, Cancelled,
    };

    public static string ToContractName(string status) => status switch
    {
        Open => "open",
        InProgress => "in_progress",
        WaitingApproval => "waiting_approval",
        Completed => "completed",
        Cancelled => "cancelled",
        _ => status.ToLowerInvariant(),
    };

    public static string? FromContractName(string? name) => name?.ToLowerInvariant() switch
    {
        "open" => Open,
        "in_progress" => InProgress,
        "waiting_approval" => WaitingApproval,
        "completed" => Completed,
        "cancelled" => Cancelled,
        _ => null,
    };

    /// <summary>
    /// Legal transitions (contract §12.5: re-open is <c>completed → open</c>
    /// only, and requires tasks.update; a completed/cancelled task accepts
    /// no other change).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedTransitions =
        new Dictionary<string, IReadOnlyList<string>>
        {
            [Open] = new[] { InProgress, WaitingApproval, Completed, Cancelled },
            [InProgress] = new[] { Open, WaitingApproval, Completed, Cancelled },
            [WaitingApproval] = new[] { Open, InProgress, Completed, Cancelled },
            [Completed] = new[] { Open },
            [Cancelled] = Array.Empty<string>(),
        };

    public static bool CanTransitionTo(string from, string to) =>
        AllowedTransitions.TryGetValue(from, out var allowed) && allowed.Contains(to);
}

/// <summary>Task priorities (entities §8.1; contract §12.1 lists low/normal/high).</summary>
public static class TaskPriorities
{
    public const string Low = "Low";
    public const string Normal = "Normal";
    public const string High = "High";
    public const string Urgent = "Urgent";

    public static readonly IReadOnlyList<string> All = new[] { Low, Normal, High, Urgent };

    public static string ToContractName(string priority) => priority.ToLowerInvariant();

    public static string? FromContractName(string? name) => name?.ToLowerInvariant() switch
    {
        "low" => Low,
        "normal" => Normal,
        "high" => High,
        "urgent" => Urgent,
        _ => null,
    };
}

/// <summary>
/// User-created work item (docs/database/02-entities.md §8.1). A task may
/// trigger one or more executions; it is NOT an execution step — it is a
/// record a person can open, complete, or reassign.
/// </summary>
public sealed class Task : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public Guid? WorkflowId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = TaskStatuses.Open;
    public string Priority { get; set; } = TaskPriorities.Normal;

    public Guid? AssignedTo { get; set; }
    public DateTime? DueAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// The task creator: the inherited <see cref="AuditableEntity.CreatedBy"/>.
    /// Guid.Empty (or null) means "system" (created by an agent/execution,
    /// contract §12.1 createdBy "system"); a real user id otherwise.
    /// Entities §8.1 has created_by NOT NULL — the base audit column is
    /// nullable, so the handler always sets it (never null in practice).
    /// </summary>
    public string CreatedByName
    {
        get
        {
            if (CreatedBy is null || CreatedBy.Value == Guid.Empty)
            {
                return "system";
            }

            return CreatedBy.Value.ToString();
        }
    }

    public Workflow? Workflow { get; set; }

    public bool CanTransitionTo(string target) => TaskStatuses.CanTransitionTo(Status, target);

    public bool TryTransitionTo(string target)
    {
        if (Status == target)
        {
            return true;
        }

        if (!CanTransitionTo(target))
        {
            return false;
        }

        Status = target;
        CompletedAt = target == TaskStatuses.Completed ? DateTime.UtcNow : null;
        return true;
    }
}
