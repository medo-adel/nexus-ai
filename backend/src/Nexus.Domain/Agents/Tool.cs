using Nexus.Domain.Common;

namespace Nexus.Domain.Agents;

/// <summary>
/// The three first tools (docs/api/01-rest-api-contracts.md §7.1).
/// The contract codes are canonical: <c>web_search</c>, <c>email</c>,
/// <c>database_readonly</c>. (The entities doc §6.3 shows example codes
/// <c>email_send</c>/<c>email_read</c>/<c>database_read</c>; the contract
/// codes win — see docs/handover/phase4.md.)
/// Global seed catalog: no OrganizationId, no soft delete.
/// </summary>
public static class ToolCodes
{
    public const string WebSearch = "web_search";
    public const string Email = "email";
    public const string DatabaseReadonly = "database_readonly";

    public static readonly IReadOnlyList<string> All = new[]
    {
        WebSearch, Email, DatabaseReadonly,
    };

    public static string Name(string code) => code switch
    {
        WebSearch => "Web Search",
        Email => "Email",
        DatabaseReadonly => "Database (read-only)",
        _ => code,
    };

    public static string Description(string code) => code switch
    {
        WebSearch => "Searches the public web. Results are untrusted external content.",
        Email => "Send/read organisation email on behalf of the agent, only where an approval (if required) has been granted. Sending email always requires human approval in v1.",
        DatabaseReadonly => "Read-only queries against the organisation's connected data. Never arbitrary SQL from the LLM against production; queries are validated/parameterised server-side.",
        _ => string.Empty,
    };

    public static string Category(string code) => code switch
    {
        WebSearch => "Search",
        Email => "Email",
        DatabaseReadonly => "Database",
        _ => "Other",
    };

    public static bool IsReadOnly(string code) => code != Email;

    /// <summary>Email sending always requires a human approval in v1.</summary>
    public static bool RequiresApproval(string code) => code == Email;
}

/// <summary>Global tool catalog row (docs/database/02-entities.md §6.3).</summary>
public sealed class Tool : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Category { get; set; } = string.Empty;
    public bool IsReadOnly { get; set; } = true;
    public bool RequiresApproval { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Which tools an agent may use, per organization (docs/database/02-entities.md §6.4).
/// IsAllowed = false explicitly denies (overrides any default).
/// </summary>
public sealed class ToolPermission : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public Guid AgentId { get; set; }
    public Guid ToolId { get; set; }
    public bool IsAllowed { get; set; } = true;
    public int? MaxCallsPerExecution { get; set; }
    public bool? RequiresApprovalOverride { get; set; }

    public Agent? Agent { get; set; }
    public Tool? Tool { get; set; }
}

/// <summary>
/// Organisation-level tool switch (docs/api/01-rest-api-contracts.md §7.3).
/// Disabling a tool here blocks it for every agent in the organisation,
/// even if the agent's own ToolPermission says allowed. This table is
/// additive to the Phase 1 entities doc (the doc has no org-level tool
/// setting); the alternative — toggling every ToolPermission row — would
/// lose the per-agent grants when re-enabled.
/// </summary>
public sealed class OrganizationToolSetting : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public string ToolCode { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public string? ConfigJson { get; set; }
}
