using System.Text.Json;
using Nexus.Application.Agents.DTOs;
using Nexus.Domain.Agents;

namespace Nexus.Application.Agents;

/// <summary>
/// Maps Agent (+ active config + tool grants) to the contract §6.1 DTO.
/// Default tool grants (must match ai-service app/tools/registry.py
/// allowed_tools_for_agent): supervisor {web_search, database_readonly,
/// email}, planning {database_readonly}, research {web_search,
/// database_readonly, email}, developer {database_readonly}, database
/// {database_readonly}, testing {database_readonly}, reviewer
/// {web_search, database_readonly}, documentation {web_search, email},
/// analyst {web_search, database_readonly, email}.
/// </summary>
public static class AgentMapper
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> DefaultToolGrants =
        new Dictionary<string, IReadOnlyList<string>>
        {
            [AgentTypes.Supervisor] = new[] { ToolCodes.WebSearch, ToolCodes.DatabaseReadonly, ToolCodes.Email },
            [AgentTypes.Planning] = new[] { ToolCodes.DatabaseReadonly },
            [AgentTypes.Research] = new[] { ToolCodes.WebSearch, ToolCodes.DatabaseReadonly, ToolCodes.Email },
            [AgentTypes.Developer] = new[] { ToolCodes.DatabaseReadonly },
            [AgentTypes.Database] = new[] { ToolCodes.DatabaseReadonly },
            [AgentTypes.Testing] = new[] { ToolCodes.DatabaseReadonly },
            [AgentTypes.Reviewer] = new[] { ToolCodes.WebSearch, ToolCodes.DatabaseReadonly },
            [AgentTypes.Documentation] = new[] { ToolCodes.WebSearch, ToolCodes.Email },
            [AgentTypes.Analyst] = new[] { ToolCodes.WebSearch, ToolCodes.DatabaseReadonly, ToolCodes.Email },
        };

    /// <summary>Agent types that may call a tool by default (contract §7.1 allowedAgentTypes).</summary>
    public static IReadOnlyList<string> DefaultAllowedAgentTypes(string toolCode)
    {
        return DefaultToolGrants
            .Where(kv => kv.Value.Contains(toolCode))
            .Select(kv => AgentTypes.ToContractName(kv.Key))
            .OrderBy(n => n)
            .ToList();
    }

    public static AgentDto ToDto(
        Agent agent,
        AgentConfig? config,
        IReadOnlyList<ToolPermission> permissions,
        IReadOnlyList<Tool> tools)
    {
        var granted = permissions
            .Where(p => p.IsAllowed && !p.IsDeleted)
            .Select(p => tools.FirstOrDefault(t => t.Id == p.ToolId)?.Code)
            .Where(c => c is not null)
            .Select(c => c!)
            .ToHashSet();

        var toolDtos = ToolCodes.All
            .Select(code => new AgentToolDto(code, granted.Contains(code)))
            .ToList();

        var (memory, maxIterations, schemaName) = ParseConfigJson(config);
        return new AgentDto(
            agent.Id,
            agent.OrganizationId,
            AgentTypes.ToContractName(agent.AgentType),
            agent.Name,
            agent.Description,
            agent.Status.ToLowerInvariant(),
            new AgentLlmDto(
                config?.LlmProvider ?? "Ollama",
                config?.LlmModel ?? "qwen2.5-coder:7b",
                config?.Temperature ?? 0.2m,
                config?.MaxTokensPerCall ?? 4096),
            toolDtos,
            memory,
            new AgentLimitsDto(
                config?.TokenBudgetPerExecution ?? 50000,
                config?.TimeoutSeconds ?? 300,
                config?.MaxRetries ?? 2,
                maxIterations),
            new AgentStructuredOutputDto(schemaName is not null, schemaName),
            agent.CreatedAt,
            agent.UpdatedAt);
    }

    /// <summary>
    /// Memory flags + maxIterations + structured-output schema name, stored
    /// in AgentConfig.MemoryConfigJson / StructuredOutputSchemaJson.
    /// maxIterations has no column in entities §6.2, so it rides in the
    /// memory JSON (documented here, not silently dropped).
    /// </summary>
    public static (AgentMemoryDto Memory, int MaxIterations, string? SchemaName) ParseConfigJson(AgentConfig? config)
    {
        var memory = new AgentMemoryDto(
            ConversationEnabled: true,
            WorkingMemoryEnabled: true,
            LongTermMemoryEnabled: true,
            EpisodicMemoryEnabled: false,
            SemanticMemoryEnabled: true);
        var maxIterations = 10;
        if (config?.MemoryConfigJson is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(config.MemoryConfigJson);
                var root = doc.RootElement;
                memory = new AgentMemoryDto(
                    GetBool(root, "conversation", true),
                    GetBool(root, "working", true),
                    GetBool(root, "longTerm", true),
                    GetBool(root, "episodic", false),
                    GetBool(root, "semantic", true));
                if (root.TryGetProperty("maxIterations", out var mi) && mi.ValueKind == JsonValueKind.Number)
                {
                    maxIterations = mi.GetInt32();
                }
            }
            catch (JsonException)
            {
                // Corrupt JSON: fall back to defaults rather than failing the read.
            }
        }

        string? schemaName = null;
        if (config?.StructuredOutputSchemaJson is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(config.StructuredOutputSchemaJson);
                if (doc.RootElement.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                {
                    schemaName = name.GetString();
                }
            }
            catch (JsonException)
            {
            }
        }

        return (memory, maxIterations, schemaName);
    }

    private static bool GetBool(JsonElement root, string property, bool fallback)
    {
        if (root.TryGetProperty(property, out var value)
            && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False))
        {
            return value.GetBoolean();
        }

        return fallback;
    }

    public static string BuildMemoryConfigJson(AgentMemoryDto memory, int maxIterations)
    {
        return JsonSerializer.Serialize(new
        {
            conversation = memory.ConversationEnabled,
            working = memory.WorkingMemoryEnabled,
            longTerm = memory.LongTermMemoryEnabled,
            episodic = memory.EpisodicMemoryEnabled,
            semantic = memory.SemanticMemoryEnabled,
            maxIterations,
        });
    }

    public static string? BuildStructuredOutputJson(AgentStructuredOutputDto structured)
    {
        if (!structured.Enabled)
        {
            return null;
        }

        return JsonSerializer.Serialize(new { name = structured.SchemaName ?? "AgentResult" });
    }
}
