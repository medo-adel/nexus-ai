using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Domain.Knowledge;

namespace Nexus.Application.Knowledge.Queries;

/// <summary>List documents (contract §10.2). Filters: status:, fileType:. Search matches title/file name.</summary>
public sealed record ListKnowledgeDocumentsQuery(
    Guid OrganizationId,
    PaginationRequest Pagination) : IRequest<PagedResult<KnowledgeDocumentDto>>;

public sealed class ListKnowledgeDocumentsQueryHandler
    : IRequestHandler<ListKnowledgeDocumentsQuery, PagedResult<KnowledgeDocumentDto>>
{
    private readonly IRepository<KnowledgeDocument> _documents;

    public ListKnowledgeDocumentsQueryHandler(IRepository<KnowledgeDocument> documents)
    {
        _documents = documents;
    }

    public async Task<PagedResult<KnowledgeDocumentDto>> Handle(
        ListKnowledgeDocumentsQuery request, CancellationToken ct)
    {
        var pagination = request.Pagination;
        var status = FilterValue(pagination.Filter, "status");
        var fileType = FilterValue(pagination.Filter, "fileType");
        var search = pagination.Search?.Trim().ToLowerInvariant();

        var page = await _documents.ListAsync(
            d => d.OrganizationId == request.OrganizationId
                && (status == null || d.Status == StatusFromContract(status))
                && (fileType == null || d.FileType == fileType.ToUpperInvariant())
                && (string.IsNullOrEmpty(search)
                    || d.Title.ToLower().Contains(search)
                    || d.OriginalFileName.ToLower().Contains(search)),
            pagination.SafePage, pagination.SafePageSize,
            orderBy: q => q.OrderByDescending(d => d.CreatedAt),
            cancellationToken: ct);

        return new PagedResult<KnowledgeDocumentDto>
        {
            Items = page.Items.Select(KnowledgeMapper.ToDto).ToList(),
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        };
    }

    private static string? StatusFromContract(string status) => status.ToLowerInvariant() switch
    {
        "indexed" => KnowledgeDocumentStatuses.Ready,
        "uploaded" => KnowledgeDocumentStatuses.Uploaded,
        "processing" => KnowledgeDocumentStatuses.Processing,
        "failed" => KnowledgeDocumentStatuses.Failed,
        _ => null,
    };

    private static string? FilterValue(string? filter, string field)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return null;
        }

        foreach (var pair in filter.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split(':', 2);
            if (parts.Length == 2 && parts[0].Trim().Equals(field, StringComparison.OrdinalIgnoreCase))
            {
                return parts[1].Trim();
            }
        }

        return null;
    }
}

/// <summary>Get one document (contract §10.6). ?version= selects an older version row of the same logical document.</summary>
public sealed record GetKnowledgeDocumentQuery(
    Guid OrganizationId,
    Guid DocumentId,
    int? Version) : IRequest<Result<KnowledgeDocumentDto>>;

public sealed class GetKnowledgeDocumentQueryHandler
    : IRequestHandler<GetKnowledgeDocumentQuery, Result<KnowledgeDocumentDto>>
{
    private readonly IRepository<KnowledgeDocument> _documents;

    public GetKnowledgeDocumentQueryHandler(IRepository<KnowledgeDocument> documents)
    {
        _documents = documents;
    }

    public async Task<Result<KnowledgeDocumentDto>> Handle(
        GetKnowledgeDocumentQuery request, CancellationToken ct)
    {
        var document = await _documents.GetByIdAsync(request.DocumentId, ct);
        if (document is null)
        {
            return Result<KnowledgeDocumentDto>.NotFound("Document not found.");
        }

        if (request.Version is not null && request.Version.Value != document.Version)
        {
            var versionRow = await _documents.FirstOrDefaultAsync(
                d => d.OrganizationId == request.OrganizationId
                    && d.LogicalDocumentKey == document.LogicalDocumentKey
                    && d.Version == request.Version.Value,
                ct);
            if (versionRow is null)
            {
                return Result<KnowledgeDocumentDto>.NotFound("Document version not found.");
            }

            document = versionRow;
        }

        return Result<KnowledgeDocumentDto>.Success(KnowledgeMapper.ToDto(document));
    }
}

/// <summary>List all versions of a logical document (contract §10.7), newest first.</summary>
public sealed record ListKnowledgeVersionsQuery(
    Guid OrganizationId,
    Guid DocumentId,
    PaginationRequest Pagination) : IRequest<Result<PagedResult<KnowledgeDocumentDto>>>;

public sealed class ListKnowledgeVersionsQueryHandler
    : IRequestHandler<ListKnowledgeVersionsQuery, Result<PagedResult<KnowledgeDocumentDto>>>
{
    private readonly IRepository<KnowledgeDocument> _documents;

    public ListKnowledgeVersionsQueryHandler(IRepository<KnowledgeDocument> documents)
    {
        _documents = documents;
    }

    public async Task<Result<PagedResult<KnowledgeDocumentDto>>> Handle(
        ListKnowledgeVersionsQuery request, CancellationToken ct)
    {
        var document = await _documents.GetByIdAsync(request.DocumentId, ct);
        if (document is null)
        {
            return Result<PagedResult<KnowledgeDocumentDto>>.NotFound("Document not found.");
        }

        var pagination = request.Pagination;
        var page = await _documents.ListAsync(
            d => d.OrganizationId == request.OrganizationId
                && d.LogicalDocumentKey == document.LogicalDocumentKey,
            pagination.SafePage, pagination.SafePageSize,
            orderBy: q => q.OrderByDescending(d => d.Version),
            cancellationToken: ct);

        return Result<PagedResult<KnowledgeDocumentDto>>.Success(new PagedResult<KnowledgeDocumentDto>
        {
            Items = page.Items.Select(KnowledgeMapper.ToDto).ToList(),
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        });
    }
}

/// <summary>List chunks of a document version (contract §10.8, citation audit), chunk_index ascending.</summary>
public sealed record ListKnowledgeChunksQuery(
    Guid OrganizationId,
    Guid DocumentId,
    int? Version,
    PaginationRequest Pagination) : IRequest<Result<PagedResult<KnowledgeChunkDto>>>;

public sealed class ListKnowledgeChunksQueryHandler
    : IRequestHandler<ListKnowledgeChunksQuery, Result<PagedResult<KnowledgeChunkDto>>>
{
    private readonly IRepository<KnowledgeDocument> _documents;
    private readonly IRepository<KnowledgeChunk> _chunks;

    public ListKnowledgeChunksQueryHandler(
        IRepository<KnowledgeDocument> documents,
        IRepository<KnowledgeChunk> chunks)
    {
        _documents = documents;
        _chunks = chunks;
    }

    public async Task<Result<PagedResult<KnowledgeChunkDto>>> Handle(
        ListKnowledgeChunksQuery request, CancellationToken ct)
    {
        var document = await _documents.GetByIdAsync(request.DocumentId, ct);
        if (document is null)
        {
            return Result<PagedResult<KnowledgeChunkDto>>.NotFound("Document not found.");
        }

        var version = request.Version ?? document.Version;
        var pagination = request.Pagination;
        var page = await _chunks.ListAsync(
            c => c.OrganizationId == request.OrganizationId
                && c.DocumentId == request.DocumentId
                && c.DocumentVersion == version,
            pagination.SafePage, pagination.SafePageSize,
            orderBy: q => q.OrderBy(c => c.ChunkIndex),
            cancellationToken: ct);

        return Result<PagedResult<KnowledgeChunkDto>>.Success(new PagedResult<KnowledgeChunkDto>
        {
            Items = page.Items.Select(KnowledgeMapper.ToDto).ToList(),
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        });
    }
}
