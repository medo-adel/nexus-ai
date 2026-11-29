using Nexus.Application.Agents;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Agents;

namespace Nexus.Infrastructure.Persistence.Seed;

/// <summary>
/// Seeds the nine system agents + default configs + default tool grants
/// for one organization (docs/database/02-entities.md §6.1/§6.2/§6.4).
/// Called from CreateOrganizationCommandHandler (after the system roles)
/// so every org starts with a working agent engine. Idempotent: existing
/// agent types are skipped. Does NOT call SaveChanges — the caller owns
/// the unit of work (org creation saves once).
/// </summary>
public sealed class AgentSeeder : IAgentSeeder
{
    private readonly IRepository<Agent> _agents;
    private readonly IRepository<AgentConfig> _configs;
    private readonly IRepository<ToolPermission> _toolPermissions;
    private readonly IRepository<Tool> _tools;

    public AgentSeeder(
        IRepository<Agent> agents,
        IRepository<AgentConfig> configs,
        IRepository<ToolPermission> toolPermissions,
        IRepository<Tool> tools)
    {
        _agents = agents;
        _configs = configs;
        _toolPermissions = toolPermissions;
        _tools = tools;
    }

    public async Task SeedAgentsAsync(Guid organizationId, Guid? createdBy, CancellationToken ct = default)
    {
        var tools = await _tools.ListAsync(null, 1, 50, cancellationToken: ct);
        var toolByCode = tools.Items.ToDictionary(t => t.Code, t => t.Id);

        foreach (var agentType in AgentTypes.All)
        {
            if (await _agents.AnyAsync(
                    a => a.OrganizationId == organizationId && a.AgentType == agentType, ct))
            {
                continue;
            }

            var agent = new Agent
            {
                OrganizationId = organizationId,
                AgentType = agentType,
                Name = AgentTypes.DisplayName(agentType),
                Description = AgentTypes.Description(agentType),
                Status = AgentStatuses.Active,
                CreatedBy = createdBy,
            };
            await _agents.AddAsync(agent, ct);

            var config = AgentConfig.DefaultFor(organizationId, agent.Id, createdBy);
            await _configs.AddAsync(config, ct);
            agent.CurrentConfigId = config.Id;
            _agents.Update(agent);

            // Default grants (must match ai-service app/tools/registry.py
            // allowed_tools_for_agent). A row is written for EVERY tool:
            // allowed or explicitly denied, so the grant state is visible.
            foreach (var code in ToolCodes.All)
            {
                if (!toolByCode.TryGetValue(code, out var toolId))
                {
                    continue;
                }

                var allowed = AgentMapper.DefaultToolGrants.TryGetValue(agentType, out var grants)
                    && grants.Contains(code);
                await _toolPermissions.AddAsync(new ToolPermission
                {
                    OrganizationId = organizationId,
                    AgentId = agent.Id,
                    ToolId = toolId,
                    IsAllowed = allowed,
                    CreatedBy = createdBy,
                }, ct);
            }
        }
    }
}
