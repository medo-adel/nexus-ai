using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Messaging;
using Nexus.Domain.Executions;
using Nexus.Domain.Knowledge;

namespace Nexus.Application.Knowledge.Commands;

/// <summary>Upload a knowledge file (contract §10.3). Ingestion is async: 202 + document in Uploaded/Processing.</summary>
public sealed record UploadKnowledgeDocumentCommand(
    Guid OrganizationId,
    Guid UserId,
    byte[] Bytes,
    string FileName,
    string? Title,
    string? Language,
    string? IdempotencyKey) : IRequest<Result<KnowledgeUploadAcceptedDto>>;

public sealed class UploadKnowledgeDocumentCommandValidator : AbstractValidator<UploadKnowledgeDocumentCommand>
{
    public UploadKnowledgeDocumentCommandValidator()
    {
        // Size (file_too_large, 413) and type (unsupported_media_type,
        // 415) are checked in the handler, not here: the validation
        // behaviour maps every FluentValidation failure to 400
        // validation_failed, and the contract requires 413/415.
        RuleFor(x => x.Bytes)
            .NotEmpty().WithErrorCode("validation_failed").WithMessage("File bytes are required.");
        RuleFor(x => x.FileName)
            .NotEmpty().WithErrorCode("validation_failed").WithMessage("File name is required.");
        RuleFor(x => x.Title).MaximumLength(300).WithErrorCode("validation_failed");
        RuleFor(x => x.Language)
            .Must(lang => lang is null || lang is "ar" or "en")
            .WithErrorCode("validation_failed").WithMessage("Language must be 'ar' or 'en'.");
    }
}

public sealed class UploadKnowledgeDocumentCommandHandler
    : IRequestHandler<UploadKnowledgeDocumentCommand, Result<KnowledgeUploadAcceptedDto>>
{
    private readonly IRepository<KnowledgeDocument> _documents;
    private readonly IRepository<Domain.Organizations.Organization> _organizations;
    private readonly IKnowledgeFileStorage _storage;
    private readonly IExecutionCommandPublisher _publisher;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAuditLogWriter _audit;

    public UploadKnowledgeDocumentCommandHandler(
        IRepository<KnowledgeDocument> documents,
        IRepository<Domain.Organizations.Organization> organizations,
        IKnowledgeFileStorage storage,
        IExecutionCommandPublisher publisher,
        IIdempotencyStore idempotency,
        IAuditLogWriter audit)
    {
        _documents = documents;
        _organizations = organizations;
        _storage = storage;
        _publisher = publisher;
        _idempotency = idempotency;
        _audit = audit;
    }

    public async Task<Result<KnowledgeUploadAcceptedDto>> Handle(
        UploadKnowledgeDocumentCommand request, CancellationToken ct)
    {
        // Contract §10.3: 413 for > 50 MB, 415 for an unsupported type.
        // Checked here (not in the validator) so the codes survive the
        // validation behaviour, which maps everything to 400.
        if (request.Bytes.Length > KnowledgeFileTypes.MaxFileSizeBytes)
        {
            return Result<KnowledgeUploadAcceptedDto>.Failure(
                "file_too_large", "File exceeds the 50 MB limit.");
        }

        var fileType = KnowledgeFileTypes.FromFileName(request.FileName);
        if (fileType is null)
        {
            return Result<KnowledgeUploadAcceptedDto>.Failure(
                "unsupported_media_type", "File type is not supported. Allowed: PDF, DOCX, TXT, MD, CSV.");
        }

        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<KnowledgeUploadAcceptedDto>.NotFound("Organization not found.");
        }

        var language = request.Language ?? organization.DefaultLanguage ?? "ar";
        var title = string.IsNullOrWhiteSpace(request.Title)
            ? Path.GetFileNameWithoutExtension(request.FileName)
            : request.Title.Trim();

        // Idempotency replay (§3.8): same key + same body -> the same document version.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"knowledge-upload:{request.IdempotencyKey}";
        var bodyHash = HashHelper.Sha256Hex(
            $"{request.OrganizationId}|{request.FileName}|{request.Bytes.Length}|{Convert.ToHexString(SHA256.HashData(request.Bytes))}");
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.BodyHash != bodyHash)
                {
                    return Result<KnowledgeUploadAcceptedDto>.Failure(
                        "idempotency_conflict", "Idempotency-Key was already used with a different request body.");
                }

                var replay = await _documents.GetByIdAsync(existing.ResourceId, ct);
                if (replay is not null)
                {
                    return Result<KnowledgeUploadAcceptedDto>.Success(ToAccepted(replay));
                }
            }
        }

        // Versioning: the same file name in the same org is a new version
        // of the same logical document (never an overwrite).
        var logicalKey = Slugify(request.FileName);
        var versions = await _documents.ListAsync(
            d => d.OrganizationId == request.OrganizationId && d.LogicalDocumentKey == logicalKey,
            1, 100, orderBy: q => q.OrderByDescending(d => d.Version), cancellationToken: ct);
        var previous = versions.Items.FirstOrDefault();

        var document = new KnowledgeDocument
        {
            OrganizationId = request.OrganizationId,
            Title = title,
            OriginalFileName = Path.GetFileName(request.FileName),
            FileType = fileType,
            FileSizeBytes = request.Bytes.Length,
            StoragePath = string.Empty, // Set after the bytes are stored.
            Language = language,
            Version = previous is null ? 1 : previous.Version + 1,
            PreviousVersionId = previous?.Id,
            LogicalDocumentKey = logicalKey,
            Status = KnowledgeDocumentStatuses.Uploaded,
            UploadedBy = request.UserId,
            CreatedBy = request.UserId,
        };
        await _documents.AddAsync(document, ct);

        var storagePath = await _storage.SaveAsync(
            request.OrganizationId, document.Id, document.Version,
            request.FileName, request.Bytes, ct);
        document.StoragePath = storagePath;

        // Dispatch ingestion (messaging §3.4 document.ingest) + the
        // document.uploaded event. Both go through the outbox: the relay
        // publishes them; a broker outage never loses the upload.
        var commandData = new Dictionary<string, object?>
        {
            ["documentId"] = document.Id.ToString(),
            ["fileName"] = document.OriginalFileName,
            ["contentType"] = KnowledgeFileTypes.ContentTypes[fileType],
            ["sizeBytes"] = document.FileSizeBytes,
            ["language"] = language,
            ["version"] = document.Version,
            ["storagePath"] = storagePath,
            ["chunking"] = new Dictionary<string, object?> { ["chunkTokens"] = 1000, ["overlapTokens"] = 200 },
            ["embeddingModel"] = "nomic-embed-text:latest",
        };
        await _publisher.PublishAsync(
            "document.ingest",
            MessagingEnvelope.BuildDocumentCommand(
                "document.ingest", request.OrganizationId, request.UserId,
                commandData, idempotencyKey: request.IdempotencyKey),
            request.OrganizationId,
            exchange: "nexus.commands",
            ct);
        await _publisher.PublishAsync(
            "document.uploaded",
            MessagingEnvelope.BuildEvent(
                "document.uploaded", request.OrganizationId, null, request.UserId,
                new Dictionary<string, object?>
                {
                    ["documentId"] = document.Id.ToString(),
                    ["version"] = document.Version,
                    ["fileName"] = document.OriginalFileName,
                    ["fileType"] = fileType,
                }),
            request.OrganizationId,
            ct: ct);

        document.TryTransitionTo(KnowledgeDocumentStatuses.Processing);
        document.UpdatedAt = DateTime.UtcNow;
        await _documents.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(bodyHash, document.Id), ct);
        }

        await _audit.WriteAsync(
            "knowledge.document.uploaded", request.OrganizationId, request.UserId,
            entityType: "KnowledgeDocument", entityId: document.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                fileName = document.OriginalFileName,
                fileType,
                version = document.Version,
                sizeBytes = document.FileSizeBytes,
            }),
            cancellationToken: ct);

        return Result<KnowledgeUploadAcceptedDto>.Success(ToAccepted(document));
    }

    private static KnowledgeUploadAcceptedDto ToAccepted(KnowledgeDocument document) => new(
        document.Id,
        document.OrganizationId,
        document.OriginalFileName,
        KnowledgeDocumentStatuses.ToContractName(document.Status),
        document.Version,
        document.CreatedAt);

    /// <summary>Logical document key: file-name slug (lowercase, safe chars). Empty slug falls back to a GUID.</summary>
    private static string Slugify(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-');
        }

        var slug = builder.ToString().Trim('-');
        while (slug.Contains("--", StringComparison.Ordinal))
        {
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        }

        return string.IsNullOrWhiteSpace(slug) ? Guid.NewGuid().ToString("N") : slug;
    }
}

/// <summary>Delete a document (contract §10.4): SQL rows + chunks + Qdrant points + stored bytes.</summary>
public sealed record DeleteKnowledgeDocumentCommand(
    Guid OrganizationId,
    Guid UserId,
    Guid DocumentId) : IRequest<Result>;

public sealed class DeleteKnowledgeDocumentCommandHandler
    : IRequestHandler<DeleteKnowledgeDocumentCommand, Result>
{
    private readonly IRepository<KnowledgeDocument> _documents;
    private readonly IRepository<KnowledgeChunk> _chunks;
    private readonly IRepository<Execution> _executions;
    private readonly IKnowledgeFileStorage _storage;
    private readonly IAiServiceClient _aiService;
    private readonly IAuditLogWriter _audit;

    public DeleteKnowledgeDocumentCommandHandler(
        IRepository<KnowledgeDocument> documents,
        IRepository<KnowledgeChunk> chunks,
        IRepository<Execution> executions,
        IKnowledgeFileStorage storage,
        IAiServiceClient aiService,
        IAuditLogWriter audit)
    {
        _documents = documents;
        _chunks = chunks;
        _executions = executions;
        _storage = storage;
        _aiService = aiService;
        _audit = audit;
    }

    public async Task<Result> Handle(DeleteKnowledgeDocumentCommand request, CancellationToken ct)
    {
        var document = await _documents.GetByIdAsync(request.DocumentId, ct);
        if (document is null)
        {
            return Result.NotFound("Document not found.");
        }

        // 409 when a running execution references this document (its input
        // carries the document id). Completed executions do not block.
        var documentIdText = request.DocumentId.ToString();
        var running = await _executions.FirstOrDefaultAsync(
            e => e.OrganizationId == request.OrganizationId
                && (e.Status == ExecutionStatuses.Pending || e.Status == ExecutionStatuses.Running || e.Status == ExecutionStatuses.Paused)
                && e.InputJson != null && e.InputJson.Contains(documentIdText),
            ct);
        if (running is not null)
        {
            return Result.Conflict("Document is referenced by a running execution.");
        }

        // Qdrant points first (per version), then SQL rows, then bytes.
        // The AI service has no Qdrant client of its own in .NET, so the
        // per-version delete route is used for every version.
        var versions = await _documents.ListAsync(
            d => d.OrganizationId == request.OrganizationId && d.LogicalDocumentKey == document.LogicalDocumentKey,
            1, 100, orderBy: q => q.OrderByDescending(d => d.Version), cancellationToken: ct);
        var failedVersions = new List<int>();
        foreach (var version in versions.Items)
        {
            var deleted = await _aiService.DeleteVersionPointsAsync(
                request.OrganizationId, version.Id, version.Version, ct);
            if (!deleted)
            {
                failedVersions.Add(version.Version);
            }
        }

        var chunks = await _chunks.ListAsync(
            c => c.OrganizationId == request.OrganizationId && c.DocumentId == request.DocumentId,
            1, 100, cancellationToken: ct);
        foreach (var chunk in chunks.Items)
        {
            _chunks.Remove(chunk);
        }

        // Soft delete (entities §4: hard delete 30 days after soft delete,
        // by a retention job — not this phase). All versions of the logical
        // document are soft-deleted together.
        foreach (var version in versions.Items)
        {
            version.IsDeleted = true;
            version.DeletedAt = DateTime.UtcNow;
            version.UpdatedAt = DateTime.UtcNow;
            version.UpdatedBy = request.UserId;
            _documents.Update(version);
        }

        await _documents.SaveChangesAsync(ct);
        await _storage.DeleteDocumentAsync(request.OrganizationId, request.DocumentId, ct);

        await _audit.WriteAsync(
            "knowledge.document.deleted", request.OrganizationId, request.UserId,
            entityType: "KnowledgeDocument", entityId: request.DocumentId,
            detailsJson: JsonSerializer.Serialize(new
            {
                fileName = document.OriginalFileName,
                versions = versions.Items.Count,
                qdrantDeleteFailedVersions = failedVersions,
            }),
            cancellationToken: ct);

        if (failedVersions.Count > 0)
        {
            // SQL + bytes are gone; the Qdrant points for these versions may
            // linger until retried. Surfaced in the audit log, not hidden.
            return Result.Failure(
                "indexing_failed",
                $"Document deleted from the database, but Qdrant points for version(s) {string.Join(", ", failedVersions)} could not be deleted (AI service unreachable).");
        }

        return Result.Success();
    }
}
