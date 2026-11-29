using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Knowledge;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Messaging;

/// <summary>
/// Applies AI-service document events to SQL Server (messaging
/// contracts §2.2, queue <c>nexus.api.document-events</c> on
/// nexus.events: <c>document.ingestion.completed</c>,
/// <c>document.ingestion.failed</c>, <c>knowledge.asked</c>).
/// Runs in a background scope with NO tenant (IgnoreQueryFilters +
/// explicit OrganizationId predicates from the envelope — the envelope
/// org is never trusted alone: the row must exist under that org).
/// All writes are idempotent (§7.2): a completed event for a version
/// already Ready is a no-op, chunk rows are upserted by
/// (documentId, chunkIndex), and a failed event never overwrites a
/// Ready document of the same version.
/// Previous versions are kept in SQL for 90 days (entities §4, citation
/// audit) — only their Qdrant points are deleted on supersede, via the
/// AI service, so old chunks can never surface in answers.
/// </summary>
public sealed class DocumentEventApplier
{
    private readonly NexusDbContext _context;
    private readonly IAiServiceClient _aiService;
    private readonly IRealtimeNotifier _notifier;
    private readonly ILogger<DocumentEventApplier> _logger;

    public DocumentEventApplier(
        NexusDbContext context,
        IAiServiceClient aiService,
        IRealtimeNotifier notifier,
        ILogger<DocumentEventApplier> logger)
    {
        _context = context;
        _aiService = aiService;
        _notifier = notifier;
        _logger = logger;
    }

    /// <summary>Applies one decoded envelope. Returns false when the event is ignored (unknown org/document).</summary>
    public async Task<bool> ApplyAsync(JsonElement envelope, CancellationToken ct)
    {
        var eventType = GetString(envelope, "eventType") ?? string.Empty;
        var eventId = GetString(envelope, "eventId") ?? string.Empty;
        if (!Guid.TryParse(GetString(envelope, "organizationId"), out var organizationId))
        {
            _logger.LogWarning("Event {EventId} ({EventType}) has no organizationId — dropped.", eventId, eventType);
            return false;
        }

        if (!envelope.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            _logger.LogWarning("Event {EventId} ({EventType}) has no data object — dropped.", eventId, eventType);
            return false;
        }

        var handled = eventType switch
        {
            "document.ingestion.completed" => await ApplyCompletedAsync(organizationId, data, ct),
            "document.ingestion.failed" => await ApplyFailedAsync(organizationId, data, ct),
            "knowledge.asked" => true, // No SQL state: the ask handler already wrote audit + conversation.
            _ => false,
        };

        if (handled)
        {
            await _context.SaveChangesAsync(ct);
        }

        return handled;
    }

    private async Task<bool> ApplyCompletedAsync(Guid orgId, JsonElement data, CancellationToken ct)
    {
        if (!Guid.TryParse(GetString(data, "documentId"), out var documentId))
        {
            return false;
        }

        var version = GetInt(data, "version");
        var document = await _context.KnowledgeDocuments.IgnoreQueryFilters()
            .FirstOrDefaultAsync(d => d.Id == documentId && d.OrganizationId == orgId && !d.IsDeleted, ct);
        if (document is null)
        {
            return false;
        }

        if (document.Version != version)
        {
            // Stale event (a newer version was uploaded since): never
            // apply an old version's chunks over the current one.
            _logger.LogWarning(
                "Ingestion completed for document {DocumentId} v{EventVersion} but current version is v{CurrentVersion} — ignored.",
                documentId, version, document.Version);
            return true;
        }

        if (document.Status == KnowledgeDocumentStatuses.Ready)
        {
            return true; // Duplicate delivery: already applied.
        }

        var embeddingModel = GetString(data, "embeddingModel") ?? "nomic-embed-text:latest";
        var chunkCount = GetInt(data, "chunkCount");
        var previousVersion = document.PreviousVersionId is not null ? document.Version - 1 : (int?)null;

        if (data.TryGetProperty("chunks", out var chunks) && chunks.ValueKind == JsonValueKind.Array)
        {
            foreach (var chunk in chunks.EnumerateArray())
            {
                if (!Guid.TryParse(GetString(chunk, "id"), out var chunkId))
                {
                    continue;
                }

                var chunkIndex = GetInt(chunk, "chunkIndex");
                var exists = await _context.KnowledgeChunks.IgnoreQueryFilters()
                    .AnyAsync(c => c.DocumentId == documentId && c.ChunkIndex == chunkIndex, ct);
                if (exists)
                {
                    continue;
                }

                var text = GetString(chunk, "text") ?? string.Empty;
                await _context.KnowledgeChunks.AddAsync(new KnowledgeChunk
                {
                    Id = chunkId,
                    OrganizationId = orgId,
                    DocumentId = documentId,
                    ChunkIndex = chunkIndex,
                    ChunkText = text,
                    TokenCount = GetInt(chunk, "tokenCount"),
                    OverlapTokens = GetInt(chunk, "overlapTokens"),
                    Language = document.Language,
                    DocumentVersion = version,
                    EmbeddingModel = embeddingModel,
                    EmbeddingStatus = KnowledgeChunkEmbeddingStatuses.Embedded,
                    CreatedAt = DateTime.UtcNow,
                }, ct);
            }
        }

        // The upload handler moves Uploaded → Processing when it dispatches
        // the ingest command; be tolerant if the event arrives first.
        if (document.Status == KnowledgeDocumentStatuses.Uploaded)
        {
            document.TryTransitionTo(KnowledgeDocumentStatuses.Processing);
        }

        document.MarkReady(chunkCount > 0 ? chunkCount : document.ChunkCount);
        document.UpdatedAt = DateTime.UtcNow;

        // Supersede: the previous version's Qdrant points must go so its
        // chunks can never be retrieved. SQL rows stay (90-day retention).
        if (previousVersion is not null)
        {
            var deleted = await _aiService.DeleteVersionPointsAsync(orgId, documentId, previousVersion.Value, ct);
            if (!deleted)
            {
                _logger.LogWarning(
                    "Superseded Qdrant points for document {DocumentId} v{Version} could not be deleted — " +
                    "the AI service was unreachable. The old version's points may still be retrievable until retried.",
                    documentId, previousVersion.Value);
            }
        }

        await _notifier.DocumentStatusChangedAsync(orgId, documentId, "indexed",
            new { documentId = documentId.ToString(), version, chunkCount }, ct);
        return true;
    }

    private async Task<bool> ApplyFailedAsync(Guid orgId, JsonElement data, CancellationToken ct)
    {
        if (!Guid.TryParse(GetString(data, "documentId"), out var documentId))
        {
            return false;
        }

        var version = GetInt(data, "version");
        var document = await _context.KnowledgeDocuments.IgnoreQueryFilters()
            .FirstOrDefaultAsync(d => d.Id == documentId && d.OrganizationId == orgId && !d.IsDeleted, ct);
        if (document is null)
        {
            return false;
        }

        if (document.Version != version || document.Status == KnowledgeDocumentStatuses.Ready)
        {
            return true; // Stale event, or a later retry already succeeded.
        }

        string? code = null;
        string? message = null;
        if (data.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            code = GetString(error, "code");
            message = GetString(error, "message");
        }

        document.MarkFailed(code ?? IngestionErrorCodes.ExtractionFailed, message ?? "Ingestion failed.");
        document.UpdatedAt = DateTime.UtcNow;

        await _notifier.DocumentStatusChangedAsync(orgId, documentId, "failed",
            new { documentId = documentId.ToString(), version, error = new { code, message } }, ct);
        return true;
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int GetInt(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Number)
        {
            return value.GetInt32();
        }

        return 0;
    }
}
