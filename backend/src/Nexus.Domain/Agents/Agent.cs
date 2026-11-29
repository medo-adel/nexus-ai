using System.ComponentModel.DataAnnotations.Schema;
using Nexus.Domain.Common;

namespace Nexus.Domain.Agents;

/// <summary>
/// The nine fixed agent types in v1 (docs/api/01-rest-api-contracts.md §6).
/// Stored PascalCase in the database (docs/database/02-entities.md §6.1);
/// the REST contract uses the lowercase forms (supervisor, planning, ...).
/// </summary>
public static class AgentTypes
{
    public const string Supervisor = "Supervisor";
    public const string Planning = "Planning";
    public const string Research = "Research";
    public const string Developer = "Developer";
    public const string Database = "Database";
    public const string Testing = "Testing";
    public const string Reviewer = "Reviewer";
    public const string Documentation = "Documentation";
    public const string Analyst = "Analyst";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Supervisor, Planning, Research, Developer, Database,
        Testing, Reviewer, Documentation, Analyst,
    };

    /// <summary>REST (lowercase) name for a stored PascalCase type.</summary>
    public static string ToContractName(string agentType) => agentType.ToLowerInvariant();

    /// <summary>Stored PascalCase type for a REST (lowercase) name; null when unknown.</summary>
    public static string? FromContractName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return All.FirstOrDefault(t =>
            string.Equals(t, name, StringComparison.OrdinalIgnoreCase));
    }

    public static string DisplayName(string agentType) => agentType switch
    {
        Supervisor => "Supervisor",
        Planning => "Planning",
        Research => "Research",
        Developer => "Developer",
        Database => "Database",
        Testing => "Testing",
        Reviewer => "Reviewer",
        Documentation => "Documentation",
        Analyst => "Analyst",
        _ => agentType,
    };

    public static string Description(string agentType) => agentType switch
    {
        Supervisor => "Coordinates the other agents and owns the overall plan.",
        Planning => "Breaks a goal into steps and dependencies.",
        Research => "Searches the web and organisation knowledge.",
        Developer => "Writes and changes code.",
        Database => "Reads organisation data (read-only).",
        Testing => "Tests outputs and changes.",
        Reviewer => "Reviews work for quality and policy compliance.",
        Documentation => "Writes and maintains documentation.",
        Analyst => "Analyses data and produces reports.",
        _ => string.Empty,
    };
}

/// <summary>
/// Agent statuses (docs/api/01-rest-api-contracts.md §6.1). Only
/// <see cref="Active"/> agents run in executions.
/// </summary>
public static class AgentStatuses
{
    public const string Draft = "Draft";
    public const string Active = "Active";
    public const string Paused = "Paused";
    public const string Disabled = "Disabled";

    public static readonly IReadOnlyList<string> All = new[] { Draft, Active, Paused, Disabled };
}

/// <summary>
/// One agent instance per organization (docs/database/02-entities.md §6.1).
/// Phase 4: exactly one row per (organization, agent_type) — the contract
/// §6.3 allows several agents of one type with distinct names, but the
/// entities doc fixes one row per (org, agent_type) while active; the
/// multi-agent-per-type option is deferred (see docs/handover/phase4.md).
/// The active configuration is <see cref="CurrentConfigId"/>; editing an
/// agent creates a new <see cref="AgentConfig"/> row and flips this pointer.
/// </summary>
public sealed class Agent : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public string AgentType { get; set; } = AgentTypes.Supervisor;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = AgentStatuses.Active;
    public Guid? CurrentConfigId { get; set; }

    public AgentConfig? CurrentConfig { get; set; }
    public ICollection<AgentConfig> Configs { get; set; } = new List<AgentConfig>();
    public ICollection<ToolPermission> ToolPermissions { get; set; } = new List<ToolPermission>();

    /// <summary>Only active agents are routed to in executions.</summary>
    [NotMapped]
    public bool IsEnabled => Status == AgentStatuses.Active;
}
