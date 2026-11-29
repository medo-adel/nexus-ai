using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Agents;

namespace Nexus.Application.Common.Services;

/// <summary>
/// Builds the per-agent config snapshots sent to the AI service
/// (Phase 4 logic, extracted in Phase 5 so the Knowledge Assistant
/// ask flow can start an execution with the same snapshots instead of
/// duplicating the builder — no behaviour change).
/// Only ACTIVE agents are included; org-disabled tools are removed
/// from the allowed lists.
/// </summary>
public sealed class AgentConfigSnapshotBuilder : IAgentConfigSnapshotBuilder
{
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<AgentConfig> _configs;
    private readonly IRepository<ToolPermission> _toolPermissions;
    private readonly IRepository<Tool> _tools;
    private readonly IRepository<OrganizationToolSetting> _toolSettings;

    public AgentConfigSnapshotBuilder(
        IRepository<Agent> agents,
        IRepository<AgentConfig> configs,
        IRepository<ToolPermission> toolPermissions,
        IRepository<Tool> tools,
        IRepository<OrganizationToolSetting> toolSettings)
    {
        _agents = agents;
        _configs = configs;
        _toolPermissions = toolPermissions;
        _tools = tools;
        _toolSettings = toolSettings;
    }

    public async Task<Dictionary<string, object?>> BuildAsync(Guid organizationId, CancellationToken ct = default)
    {
        var agents = await _agents.ListAsync(
            a => a.OrganizationId == organizationId && a.Status == AgentStatuses.Active,
            1, 50, cancellationToken: ct);
        var tools = await _tools.ListAsync(null, 1, 50, cancellationToken: ct);
        var toolById = tools.Items.ToDictionary(t => t.Id, t => t.Code);
        var settings = await _toolSettings.ListAsync(
            s => s.OrganizationId == organizationId, 1, 50, cancellationToken: ct);
        var disabledTools = settings.Items
            .Where(s => !s.IsEnabled)
            .Select(s => s.ToolCode)
            .ToHashSet();

        var result = new Dictionary<string, object?>();
        foreach (var agent in agents.Items)
        {
            var config = agent.CurrentConfigId is null
                ? null
                : await _configs.GetByIdAsync(agent.CurrentConfigId.Value, ct);
            var grants = await _toolPermissions.ListAsync(
                p => p.AgentId == agent.Id && p.IsAllowed, 1, 50, cancellationToken: ct);
            var allowed = grants.Items
                .Select(p => toolById.GetValueOrDefault(p.ToolId))
                .Where(c => c is not null && !disabledTools.Contains(c))
                .Select(c => c!)
                .Distinct()
                .ToList();

            result[AgentTypes.ToContractName(agent.AgentType)] = new Dictionary<string, object?>
            {
                ["model"] = config?.LlmModel ?? "qwen2.5-coder:7b",
                ["temperature"] = config?.Temperature ?? 0.2m,
                ["max_tokens_per_call"] = config?.MaxTokensPerCall ?? 4096,
                ["token_budget_per_execution"] = config?.TokenBudgetPerExecution ?? 50000,
                ["timeout_seconds"] = config?.TimeoutSeconds ?? 300,
                ["max_retries"] = config?.MaxRetries ?? 2,
                ["system_instructions"] = config?.SystemInstructions ?? string.Empty,
                ["allowed_tools"] = allowed,
            };
        }

        return result;
    }
}
