using Nexus.Domain.Common;

namespace Nexus.Domain.Workflows;

/// <summary>Workflow instance statuses (entities §7.2).</summary>
public static class WorkflowStatuses
{
    public const string Active = "Active";
    public const string Paused = "Paused";
    public const string Disabled = "Disabled";

    public static string ToContractName(string status) => status.ToLowerInvariant();

    public static string? FromContractName(string? name) => name?.ToLowerInvariant() switch
    {
        "active" => Active,
        "paused" => Paused,
        "disabled" => Disabled,
        _ => null,
    };
}

/// <summary>
/// An organization's instantiated workflow based on a definition
/// (docs/database/02-entities.md §7.2). A definition is the template;
/// a workflow is the org's live instance of it.
///
/// Phase 6: entity + migration only — there is no contract endpoint for
/// workflow instances (contract §8 covers definitions), so no controller
/// or Application commands exist for instances in this phase.
/// <c>ScheduleCron</c> is a STORED FIELD ONLY: no scheduler exists in
/// Phase 6, so a cron value never triggers a run on its own.
/// </summary>
public sealed class Workflow : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public Guid WorkflowDefinitionId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = WorkflowStatuses.Active;

    /// <summary>
    /// Cron expression when the workflow runs on a schedule. NULL =
    /// manual / event-triggered only. STORED FIELD ONLY in Phase 6 —
    /// no scheduler reads it.
    /// </summary>
    public string? ScheduleCron { get; set; }

    public WorkflowDefinition? Definition { get; set; }
    public ICollection<Task> Tasks { get; set; } = new List<Task>();
}
