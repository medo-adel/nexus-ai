using Nexus.Domain.Common;

namespace Nexus.Domain.Executions;

/// <summary>
/// Execution statuses. Stored PascalCase (docs/database/02-entities.md §8.2);
/// the REST contract (§9.1) uses the lowercase forms (queued, running, ...).
/// </summary>
public static class ExecutionStatuses
{
    public const string Pending = "Pending";           // queued
    public const string Running = "Running";
    public const string Paused = "Paused";
    public const string WaitingApproval = "WaitingApproval";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string TimedOut = "TimedOut";

    public static readonly IReadOnlyList<string> Terminal = new[]
    {
        Completed, Failed, Cancelled, TimedOut,
    };

    public static bool IsTerminal(string status) => Terminal.Contains(status);

    /// <summary>REST (lowercase) name for a stored status.</summary>
    public static string ToContractName(string status) => status switch
    {
        Pending => "queued",
        Running => "running",
        Paused => "paused",
        WaitingApproval => "waiting_approval",
        Completed => "completed",
        Failed => "failed",
        Cancelled => "cancelled",
        TimedOut => "timed_out",
        _ => status.ToLowerInvariant(),
    };
}

/// <summary>
/// One run of a workflow / task / ad-hoc request (docs/database/02-entities.md §8.2).
/// Ad-hoc executions (Phase 4) have WorkflowId / WorkflowDefinitionId null.
/// Status transitions are guarded: terminal states never move, and only the
/// transitions in <see cref="AllowedTransitions"/> are legal. Event
/// application (from the AI service) uses the same guards, so a late or
/// duplicate event can never move a finished execution backwards.
/// </summary>
public sealed class Execution : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public Guid? WorkflowId { get; set; }
    public Guid? WorkflowDefinitionId { get; set; }
    public int? WorkflowDefinitionVersion { get; set; }
    public Guid? TaskId { get; set; }
    public Guid TriggeredBy { get; set; }
    public string TriggerType { get; set; } = "Manual";
    public string? ClientRequestId { get; set; }
    public string Status { get; set; } = ExecutionStatuses.Pending;
    public Guid? CurrentAgentId { get; set; }
    public string? CurrentAgentType { get; set; }
    public string? CurrentStep { get; set; }
    public string? InputJson { get; set; }
    public string? OutputJson { get; set; }
    public int TotalPromptTokens { get; set; }
    public int TotalCompletionTokens { get; set; }
    public int TotalTokens { get; set; }
    public decimal CostEstimate { get; set; }
    public string Currency { get; set; } = "USD";
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public ICollection<ExecutionStep> Steps { get; set; } = new List<ExecutionStep>();

    /// <summary>Legal transitions (contract §9.1 + §9.6–§9.9).</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedTransitions =
        new Dictionary<string, IReadOnlyList<string>>
        {
            [ExecutionStatuses.Pending] = new[]
                { ExecutionStatuses.Running, ExecutionStatuses.Paused, ExecutionStatuses.Cancelled, ExecutionStatuses.Failed, ExecutionStatuses.TimedOut },
            [ExecutionStatuses.Running] = new[]
                { ExecutionStatuses.Paused, ExecutionStatuses.WaitingApproval, ExecutionStatuses.Completed, ExecutionStatuses.Failed, ExecutionStatuses.Cancelled, ExecutionStatuses.TimedOut },
            [ExecutionStatuses.Paused] = new[]
                { ExecutionStatuses.Running, ExecutionStatuses.Cancelled },
            [ExecutionStatuses.WaitingApproval] = new[]
                { ExecutionStatuses.Running, ExecutionStatuses.Failed, ExecutionStatuses.Cancelled, ExecutionStatuses.Paused },
            [ExecutionStatuses.Completed] = Array.Empty<string>(),
            [ExecutionStatuses.Failed] = new[] { ExecutionStatuses.Pending },
            [ExecutionStatuses.Cancelled] = Array.Empty<string>(),
            [ExecutionStatuses.TimedOut] = Array.Empty<string>(),
        };

    public bool CanTransitionTo(string target) =>
        AllowedTransitions.TryGetValue(Status, out var allowed) && allowed.Contains(target);

    /// <summary>Attempts a transition; returns false (no state change) when illegal.</summary>
    public bool TryTransitionTo(string target, string? error = null)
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
        if (target == ExecutionStatuses.Running && StartedAt is null)
        {
            StartedAt = DateTime.UtcNow;
        }

        if (ExecutionStatuses.IsTerminal(target))
        {
            CompletedAt = DateTime.UtcNow;
        }

        _ = error;
        return true;
    }

    public bool MarkFailed(string errorCode, string errorMessage)
    {
        if (!TryTransitionTo(ExecutionStatuses.Failed))
        {
            return false;
        }

        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        return true;
    }

    public bool MarkCompleted(string? outputJson)
    {
        if (!TryTransitionTo(ExecutionStatuses.Completed))
        {
            return false;
        }

        OutputJson = outputJson;
        return true;
    }

    /// <summary>Applies absolute token totals from an event (idempotent: sets, never adds).</summary>
    public void ApplyTokenUsage(int promptTokens, int completionTokens)
    {
        TotalPromptTokens = promptTokens;
        TotalCompletionTokens = completionTokens;
        TotalTokens = promptTokens + completionTokens;
    }
}

/// <summary>Step statuses (contract §9.2): pending | running | waiting_approval | completed | failed | skipped | cancelled.</summary>
public static class ExecutionStepStatuses
{
    public const string Pending = "Pending";
    public const string Running = "Running";
    public const string WaitingApproval = "WaitingApproval";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Skipped = "Skipped";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// One step inside an execution (docs/database/02-entities.md §8.3).
/// Append-only once completed; no UpdatedAt / soft-delete columns.
/// </summary>
public sealed class ExecutionStep : BaseEntity
{
    public Guid OrganizationId { get; set; }
    public Guid ExecutionId { get; set; }
    public int StepOrder { get; set; }

    /// <summary>
    /// The AI service's step id (e.g. "research-a1b2c3d4"), used as the
    /// contract §9.2 stepId. Additive column (the entities doc §8.3 has
    /// no step-id string — step_order is the DB identity; StepKey is the
    /// cross-service identity). Null for steps created before Phase 4.
    /// </summary>
    public string? StepKey { get; set; }
    public Guid? AgentId { get; set; }
    public Guid? AgentConfigId { get; set; }
    public string? AgentType { get; set; }
    public string StepType { get; set; } = "LlmCall";
    public string? ToolCode { get; set; }
    public string Status { get; set; } = ExecutionStepStatuses.Pending;
    public string? InputJson { get; set; }
    public string? OutputJson { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public long? DurationMs { get; set; }
    public int RetryCount { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Execution? Execution { get; set; }
}
