using Nexus.Domain.Common;
using Nexus.Domain.Knowledge;

namespace Nexus.Domain.Memory;

/// <summary>Memory types (docs/database/02-entities.md §9.3).</summary>
public static class MemoryTypes
{
    public const string Conversation = "Conversation";
    public const string Working = "Working";
    public const string LongTerm = "LongTerm";
    public const string Episodic = "Episodic";
    public const string Semantic = "Semantic";
    public const string OrgKnowledge = "OrgKnowledge";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Conversation, Working, LongTerm, Episodic, Semantic, OrgKnowledge,
    };
}

public static class MemoryScopes
{
    public const string User = "User";
    public const string Organization = "Organization";
}

/// <summary>
/// Retention deadlines (docs/database/02-entities.md §4):
/// conversation 90 days after last access, episodic 1 year,
/// long-term / semantic / org knowledge while the org exists (no expiry).
/// </summary>
public static class MemoryRetention
{
    public const int ConversationRetentionDays = 90;
    public const int EpisodicRetentionDays = 365;

    public static DateTime? ExpiresAt(string memoryType, DateTime createdAt, DateTime? lastAccessedAt)
    {
        if (memoryType == MemoryTypes.Conversation)
        {
            return (lastAccessedAt ?? createdAt).AddDays(ConversationRetentionDays);
        }

        if (memoryType == MemoryTypes.Episodic)
        {
            return createdAt.AddDays(EpisodicRetentionDays);
        }

        return null;
    }

    public static bool IsExpired(string memoryType, DateTime createdAt, DateTime? lastAccessedAt, DateTime? now = null)
    {
        var deadline = ExpiresAt(memoryType, createdAt, lastAccessedAt);
        if (deadline is null) return false;
        return (now ?? DateTime.UtcNow) >= deadline.Value;
    }
}

/// <summary>
/// Memory metadata + text (docs/database/02-entities.md §9.3).
/// Vectors live in Qdrant (memories collection, point ID = this row's
/// Id); this table is the source of truth for the text and retention.
/// User-scope memories require UserId; Organization-scope memories
/// have UserId null (enforced by CHECK + the constructor guard below).
/// </summary>
public sealed class Memory : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public Guid? UserId { get; set; }
    public string MemoryType { get; set; } = MemoryTypes.LongTerm;
    public string Scope { get; set; } = MemoryScopes.Organization;
    public string? Title { get; set; }
    public string ContentText { get; set; } = string.Empty;
    public decimal? RelevanceScore { get; set; }
    public Guid? SourceExecutionId { get; set; }
    public Guid? SourceDocumentId { get; set; }
    public string EmbeddingModel { get; set; } = "nomic-embed-text:latest";
    public string EmbeddingStatus { get; set; } = KnowledgeChunkEmbeddingStatuses.Pending;
    public DateTime? LastAccessedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }

    /// <summary>Validates the scope/user rule; returns an error message or null.</summary>
    public string? ValidateScope()
    {
        if (Scope == MemoryScopes.User && UserId is null)
        {
            return "User-scope memories require user_id.";
        }

        if (Scope == MemoryScopes.Organization && UserId is not null)
        {
            return "Organization-scope memories must have user_id null.";
        }

        return null;
    }

    public bool IsExpired(DateTime? now = null) =>
        MemoryRetention.IsExpired(MemoryType, CreatedAt, LastAccessedAt, now);
}

/// <summary>
/// A Q&A conversation (contract §11.1) — the user-visible form of
/// conversation memory. Messages live in <see cref="ConversationMessage"/>.
/// </summary>
public sealed class Conversation : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }
    public string? Title { get; set; }
    public string Language { get; set; } = "ar";

    public ICollection<ConversationMessage> Messages { get; set; } = new List<ConversationMessage>();
}

/// <summary>One message in a conversation (contract §11.1).</summary>
public sealed class ConversationMessage : BaseEntity
{
    public Guid OrganizationId { get; set; }
    public Guid ConversationId { get; set; }
    public string Role { get; set; } = "user"; // user | assistant
    public string Content { get; set; } = string.Empty;
    public Guid? ExecutionId { get; set; }

    /// <summary>JSON array of { documentId, chunkId } citations (assistant turns).</summary>
    public string? CitationsJson { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Conversation? Conversation { get; set; }
}
