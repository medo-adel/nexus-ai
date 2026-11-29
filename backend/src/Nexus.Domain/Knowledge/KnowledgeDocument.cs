using Nexus.Domain.Common;

namespace Nexus.Domain.Knowledge;

/// <summary>
/// Knowledge-document statuses (docs/database/02-entities.md §9.1).
/// Stored PascalCase; the REST contract (§10.1) renders Ready as "indexed".
/// </summary>
public static class KnowledgeDocumentStatuses
{
    public const string Uploaded = "Uploaded";
    public const string Processing = "Processing";
    public const string Ready = "Ready";
    public const string Failed = "Failed";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Uploaded, Processing, Ready, Failed,
    };

    /// <summary>REST (contract §10.1) name for a stored status.</summary>
    public static string ToContractName(string status) => status switch
    {
        Ready => "indexed",
        Uploaded => "uploaded",
        Processing => "processing",
        Failed => "failed",
        _ => status.ToLowerInvariant(),
    };
}

/// <summary>File types (contract §10). Max 50 MB = 52,428,800 bytes.</summary>
public static class KnowledgeFileTypes
{
    public const string Pdf = "PDF";
    public const string Docx = "DOCX";
    public const string Txt = "TXT";
    public const string Md = "MD";
    public const string Csv = "CSV";

    public static readonly IReadOnlyList<string> All = new[] { Pdf, Docx, Txt, Md, Csv };

    public const long MaxFileSizeBytes = 52_428_800;

    public static readonly IReadOnlyDictionary<string, string> ContentTypes =
        new Dictionary<string, string>
        {
            [Pdf] = "application/pdf",
            [Docx] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            [Txt] = "text/plain",
            [Md] = "text/markdown",
            [Csv] = "text/csv",
        };

    public static string? FromFileName(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        if (lower.EndsWith(".pdf")) return Pdf;
        if (lower.EndsWith(".docx")) return Docx;
        if (lower.EndsWith(".txt")) return Txt;
        if (lower.EndsWith(".md") || lower.EndsWith(".markdown")) return Md;
        if (lower.EndsWith(".csv")) return Csv;
        return null;
    }
}

/// <summary>Ingestion error codes (contract §10.1).</summary>
public static class IngestionErrorCodes
{
    public const string ExtractionFailed = "extraction_failed";
    public const string ChunkingFailed = "chunking_failed";
    public const string EmbeddingFailed = "embedding_failed";
    public const string IndexingFailed = "indexing_failed";
    public const string UnsupportedContent = "unsupported_content";

    public static readonly IReadOnlyList<string> All = new[]
    {
        ExtractionFailed, ChunkingFailed, EmbeddingFailed, IndexingFailed, UnsupportedContent,
    };
}

/// <summary>
/// An uploaded knowledge file + its version + processing status
/// (docs/database/02-entities.md §9.1). Metadata lives here; embeddings
/// live in Qdrant; the file bytes live in local file storage (Docker
/// volume) — <see cref="StoragePath"/> is a relative path, never a URL.
/// A re-upload creates a NEW row pointing at the prior row via
/// <see cref="PreviousVersionId"/> — never an overwrite.
/// </summary>
public sealed class KnowledgeDocument : AuditableEntity
{
    public Guid OrganizationId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string FileType { get; set; } = KnowledgeFileTypes.Pdf;
    public long FileSizeBytes { get; set; }
    public string StoragePath { get; set; } = string.Empty;
    public string Language { get; set; } = "ar";
    public int Version { get; set; } = 1;
    public Guid? PreviousVersionId { get; set; }
    public string LogicalDocumentKey { get; set; } = string.Empty;
    public string Status { get; set; } = KnowledgeDocumentStatuses.Uploaded;
    public int ChunkCount { get; set; }

    /// <summary>
    /// Machine error code when <see cref="Status"/> is Failed
    /// (contract §10.1). Additive: the entities doc §9.1 has only
    /// error_message; the code is needed to render the contract error
    /// object { code, message }.
    /// </summary>
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public Guid UploadedBy { get; set; }

    public KnowledgeDocument? PreviousVersion { get; set; }
    public ICollection<KnowledgeChunk> Chunks { get; set; } = new List<KnowledgeChunk>();

    /// <summary>Status transitions: Uploaded → Processing → Ready/Failed. Never backwards.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedTransitions =
        new Dictionary<string, IReadOnlyList<string>>
        {
            [KnowledgeDocumentStatuses.Uploaded] = new[]
                { KnowledgeDocumentStatuses.Processing, KnowledgeDocumentStatuses.Failed },
            [KnowledgeDocumentStatuses.Processing] = new[]
                { KnowledgeDocumentStatuses.Ready, KnowledgeDocumentStatuses.Failed },
            [KnowledgeDocumentStatuses.Ready] = Array.Empty<string>(),
            [KnowledgeDocumentStatuses.Failed] = new[] { KnowledgeDocumentStatuses.Processing },
        };

    public bool CanTransitionTo(string target) =>
        AllowedTransitions.TryGetValue(Status, out var allowed) && allowed.Contains(target);

    public bool TryTransitionTo(string target)
    {
        if (Status == target) return true;
        if (!CanTransitionTo(target)) return false;
        Status = target;
        return true;
    }

    public bool MarkFailed(string errorCode, string errorMessage)
    {
        if (!TryTransitionTo(KnowledgeDocumentStatuses.Failed)) return false;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        return true;
    }

    public bool MarkReady(int chunkCount)
    {
        if (!TryTransitionTo(KnowledgeDocumentStatuses.Ready)) return false;
        ChunkCount = chunkCount;
        ErrorCode = null;
        ErrorMessage = null;
        return true;
    }
}

/// <summary>
/// Chunk metadata + chunk text for one version of one document
/// (docs/database/02-entities.md §9.2). The embedding vector lives in
/// Qdrant (point ID = this row's Id); this table is the source of truth
/// for the text. Chunks are immutable once embedded.
/// </summary>
public sealed class KnowledgeChunk : BaseEntity
{
    public Guid OrganizationId { get; set; }
    public Guid DocumentId { get; set; }
    public int ChunkIndex { get; set; }
    public string ChunkText { get; set; } = string.Empty;
    public int TokenCount { get; set; }
    public int OverlapTokens { get; set; } = 200;
    public string Language { get; set; } = "ar";
    public int DocumentVersion { get; set; }
    public string EmbeddingModel { get; set; } = "nomic-embed-text:latest";
    public string EmbeddingStatus { get; set; } = KnowledgeChunkEmbeddingStatuses.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public KnowledgeDocument? Document { get; set; }
}

public static class KnowledgeChunkEmbeddingStatuses
{
    public const string Pending = "Pending";
    public const string Embedded = "Embedded";
    public const string Failed = "Failed";
}
