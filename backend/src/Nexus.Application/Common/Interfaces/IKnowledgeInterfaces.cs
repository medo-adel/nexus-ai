namespace Nexus.Application.Common.Interfaces;

/// <summary>
/// Local file storage for uploaded knowledge bytes (docs/database/
/// 02-entities.md §9.1: bytes live in a Docker volume; the DB records
/// the relative path, never a public URL). Layout:
/// <c>{orgId}/{documentId}/v{version}/{safe-file-name}</c>.
/// </summary>
public interface IKnowledgeFileStorage
{
    /// <summary>Saves bytes and returns the relative storage path.</summary>
    Task<string> SaveAsync(
        Guid organizationId, Guid documentId, int version, string fileName,
        byte[] bytes, CancellationToken ct = default);

    /// <summary>Deletes all stored files for one document (all versions).</summary>
    Task DeleteDocumentAsync(Guid organizationId, Guid documentId, CancellationToken ct = default);

    /// <summary>Deletes one stored version's file.</summary>
    Task DeleteVersionAsync(Guid organizationId, Guid documentId, int version, CancellationToken ct = default);

    /// <summary>Sanitizes a client-supplied file name (no directories, no traversal).</summary>
    string SafeFileName(string fileName);
}

/// <summary>
/// Event deduplication store (messaging contracts §4.4 / §7.2:
/// <c>nexus:dedup:event:{eventId}</c>, TTL 24h). Redis-backed in
/// production; the in-memory implementation is an explicitly labelled
/// fallback for single-instance dev/test only.
/// </summary>
public interface IEventDedupStore
{
    /// <summary>
    /// Returns true when this eventId was NOT seen before (and marks it
    /// seen); false when it is a duplicate. TTL 24 hours.
    /// </summary>
    Task<bool> TryMarkSeenAsync(string eventId, CancellationToken ct = default);
}

/// <summary>Builds the per-agent config snapshots sent to the AI service.</summary>
public interface IAgentConfigSnapshotBuilder
{
    Task<Dictionary<string, object?>> BuildAsync(Guid organizationId, CancellationToken ct = default);
}
