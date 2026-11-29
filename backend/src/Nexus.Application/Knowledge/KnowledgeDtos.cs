using Nexus.Domain.Knowledge;

namespace Nexus.Application.Knowledge;

/// <summary>DTOs for the knowledge API (contract §10.1).</summary>

public sealed record KnowledgeErrorDto(string Code, string Message);

public sealed record KnowledgeDocumentDto(
    Guid Id,
    Guid OrganizationId,
    string Title,
    string OriginalFileName,
    string FileType,
    string ContentType,
    long FileSizeBytes,
    string Language,
    int Version,
    string Status,
    int ChunkCount,
    KnowledgeErrorDto? Error,
    Guid UploadedBy,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public sealed record KnowledgeChunkDto(
    Guid Id,
    Guid DocumentId,
    int ChunkIndex,
    string ChunkText,
    int TokenCount,
    int OverlapTokens,
    string Language,
    int DocumentVersion,
    string EmbeddingModel,
    string EmbeddingStatus,
    DateTime CreatedAt);

/// <summary>202 response for an accepted upload (contract §10.3).</summary>
public sealed record KnowledgeUploadAcceptedDto(
    Guid Id,
    Guid OrganizationId,
    string FileName,
    string Status,
    int Version,
    DateTime CreatedAt);

/// <summary>202 response for an accepted ask (contract §10.5).</summary>
public sealed record AskKnowledgeAcceptedDto(
    Guid ExecutionId,
    Guid ConversationId,
    string Status,
    DateTime CreatedAt);

public static class KnowledgeMapper
{
    public static KnowledgeDocumentDto ToDto(KnowledgeDocument document) => new(
        document.Id,
        document.OrganizationId,
        document.Title,
        document.OriginalFileName,
        document.FileType,
        KnowledgeFileTypes.ContentTypes.GetValueOrDefault(document.FileType, "application/octet-stream"),
        document.FileSizeBytes,
        document.Language,
        document.Version,
        KnowledgeDocumentStatuses.ToContractName(document.Status),
        document.ChunkCount,
        document.ErrorCode is null
            ? null
            : new KnowledgeErrorDto(document.ErrorCode, document.ErrorMessage ?? string.Empty),
        document.UploadedBy,
        document.CreatedAt,
        document.UpdatedAt);

    public static KnowledgeChunkDto ToDto(KnowledgeChunk chunk) => new(
        chunk.Id,
        chunk.DocumentId,
        chunk.ChunkIndex,
        chunk.ChunkText,
        chunk.TokenCount,
        chunk.OverlapTokens,
        chunk.Language,
        chunk.DocumentVersion,
        chunk.EmbeddingModel,
        chunk.EmbeddingStatus,
        chunk.CreatedAt);
}
