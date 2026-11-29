using Nexus.Domain.Common;

namespace Nexus.Domain.Workflows;

/// <summary>
/// Workflow definition statuses (contract §8.1: draft | active | archived).
/// Only <c>active</c> definitions can be executed.
///
/// DEVIATION from entities §7.1: the doc specifies an <c>is_active</c> bit.
/// The REST contract (§8.1) specifies a three-state status, which the bit
/// cannot express (draft vs archived matters: archived is read-only
/// history, draft cannot execute). The entity stores <see cref="WorkflowDefinition.Status"/>
/// (PascalCase) and <see cref="WorkflowDefinition.IsActive"/> is derived
/// (<c>Status == Active</c>); the migration stores the Status column, not
/// an is_active bit.
/// </summary>
public static class WorkflowDefinitionStatuses
{
    public const string Draft = "Draft";
    public const string Active = "Active";
    public const string Archived = "Archived";

    public static string ToContractName(string status) => status switch
    {
        Draft => "draft",
        Active => "active",
        Archived => "archived",
        _ => status.ToLowerInvariant(),
    };

    public static string? FromContractName(string? name) => name?.ToLowerInvariant() switch
    {
        "draft" => Draft,
        "active" => Active,
        "archived" => Archived,
        _ => null,
    };
}

/// <summary>Orchestration modes (contract §8.1).</summary>
public static class WorkflowModes
{
    public const string Sequential = "sequential";
    public const string Parallel = "parallel";
    public const string Conditional = "conditional";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Sequential, Parallel, Conditional,
    };
}

/// <summary>What happens when a human approval expires (entities §7.1).</summary>
public static class OnApprovalExpiredOptions
{
    public const string Cancel = "Cancel";
    public const string Pause = "Pause";

    public static readonly IReadOnlyList<string> All = new[] { Cancel, Pause };
}

/// <summary>
/// Reusable LangGraph workflow template (docs/database/02-entities.md §7.1).
/// Versioned: every PUT that changes steps/mode creates a NEW row with
/// version + 1 (same OrganizationId + Name); the API's {workflowId} is the
/// id of any version row of the family, and handlers resolve the family
/// by (OrganizationId, Name). Executions record the exact version row id
/// they ran, so an execution is always reproducible from its definition.
/// </summary>
public sealed class WorkflowDefinition : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int Version { get; set; } = 1;
    public string Status { get; set; } = WorkflowDefinitionStatuses.Draft;

    /// <summary>Derived from Status (see the deviation note above).</summary>
    public bool IsActive => Status == WorkflowDefinitionStatuses.Active;

    /// <summary>
    /// LangGraph definition JSON: nodes (agents), edges, routing
    /// (sequential / parallel / conditional), dependencies. Must be valid
    /// JSON; the structure is validated by <see cref="WorkflowStructure"/>.
    /// </summary>
    public string DefinitionJson { get; set; } = string.Empty;

    public int MaxDurationSeconds { get; set; } = 3600;
    public int MaxIterations { get; set; } = 50;
    public string OnApprovalExpired { get; set; } = OnApprovalExpiredOptions.Cancel;
    public bool RequiresApproval { get; set; }

    public ICollection<Workflow> Instances { get; set; } = new List<Workflow>();
}
