using Nexus.Domain.Common;

namespace Nexus.Domain.Agents;

/// <summary>
/// Versioned, immutable agent configuration (docs/database/02-entities.md §6.2).
/// Editing creates a new row (Version+1) and flips the agent's
/// CurrentConfigId; exactly one config per agent has IsActive = 1.
/// No UpdatedAt / soft-delete columns: configs are never edited in place.
/// </summary>
public sealed class AgentConfig : BaseEntity
{
    public Guid OrganizationId { get; set; }
    public Guid AgentId { get; set; }
    public int Version { get; set; } = 1;
    public bool IsActive { get; set; }
    public string LlmProvider { get; set; } = "Ollama";
    public string LlmModel { get; set; } = "qwen2.5-coder:7b";
    public string EmbeddingModel { get; set; } = "nomic-embed-text:latest";
    public string SystemInstructions { get; set; } = string.Empty;
    public decimal Temperature { get; set; } = 0.2m;
    public int MaxTokensPerCall { get; set; } = 4096;
    public int TokenBudgetPerExecution { get; set; } = 50000;
    public int TimeoutSeconds { get; set; } = 300;
    public int MaxRetries { get; set; } = 2;
    public string? MemoryConfigJson { get; set; }
    public string? StructuredOutputSchemaJson { get; set; }
    public string? CredentialReference { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Guid? CreatedBy { get; set; }

    public Agent? Agent { get; set; }

    /// <summary>Default config values for a fresh agent of the given type.</summary>
    public static AgentConfig DefaultFor(Guid organizationId, Guid agentId, Guid? createdBy = null)
    {
        return new AgentConfig
        {
            OrganizationId = organizationId,
            AgentId = agentId,
            Version = 1,
            IsActive = true,
            LlmProvider = "Ollama",
            LlmModel = "qwen2.5-coder:7b",
            EmbeddingModel = "nomic-embed-text:latest",
            SystemInstructions = string.Empty,
            Temperature = 0.2m,
            MaxTokensPerCall = 4096,
            TokenBudgetPerExecution = 50000,
            TimeoutSeconds = 300,
            MaxRetries = 2,
            CreatedBy = createdBy,
        };
    }
}
