namespace Nexus.Application.Agents.DTOs;

/// <summary>Agent object (docs/api/01-rest-api-contracts.md §6.1). JSON is camelCase on the wire.</summary>
public sealed record AgentDto(
    Guid Id,
    Guid OrganizationId,
    string AgentType,
    string Name,
    string? Description,
    string Status,
    AgentLlmDto Llm,
    IReadOnlyList<AgentToolDto> Tools,
    AgentMemoryDto Memory,
    AgentLimitsDto Limits,
    AgentStructuredOutputDto StructuredOutput,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public sealed record AgentLlmDto(string Provider, string Model, decimal Temperature, int MaxTokens);

public sealed record AgentToolDto(string Tool, bool Enabled);

public sealed record AgentMemoryDto(
    bool ConversationEnabled,
    bool WorkingMemoryEnabled,
    bool LongTermMemoryEnabled,
    bool EpisodicMemoryEnabled,
    bool SemanticMemoryEnabled);

public sealed record AgentLimitsDto(int TokenBudget, int TimeoutSeconds, int MaxRetries, int MaxIterations);

public sealed record AgentStructuredOutputDto(bool Enabled, string? SchemaName);

/// <summary>Agent type descriptor (§6.9).</summary>
public sealed record AgentTypeDto(string Type, string Name, string Description);

/// <summary>Tool object (contract §7.1).</summary>
public sealed record ToolDto(
    string Tool,
    string Name,
    string Description,
    bool Enabled,
    IDictionary<string, object?>? Config,
    IReadOnlyList<string> AllowedAgentTypes);
