using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Knowledge.Commands;
using Nexus.Application.Knowledge.Queries;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>
/// Knowledge (docs/api/01-rest-api-contracts.md §10): documents,
/// upload, ask, versions, chunks. The public REST surface; ingestion
/// itself runs async via RabbitMQ + the AI service.
/// </summary>
[Route("api/v1/organizations/{organizationId:guid}/knowledge")]
public sealed class KnowledgeController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public KnowledgeController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    /// <summary>GET .../knowledge/documents (§10.2). List envelope; filter status:/fileType:.</summary>
    [HttpGet("documents")]
    [Authorize(Policy = PermissionCatalog.KnowledgeRead)]
    public async Task<IActionResult> ListDocuments(Guid organizationId, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new ListKnowledgeDocumentsQuery(organizationId, PaginationFromQuery()), ct);
        return Ok(result);
    }

    /// <summary>POST .../knowledge/documents (§10.3). multipart/form-data: file + language? + title?. 202 accepted.</summary>
    [HttpPost("documents")]
    [Authorize(Policy = PermissionCatalog.KnowledgeUpload)]
    [RequestSizeLimit(52_428_800)]
    public async Task<IActionResult> UploadDocument(
        Guid organizationId,
        [FromForm] UploadDocumentForm form,
        CancellationToken ct)
    {
        if (form?.File is null)
        {
            return ErrorResult("validation_failed", "File is required.");
        }

        await using var stream = new MemoryStream();
        await form.File.CopyToAsync(stream, ct);
        var result = await _mediator.Send(new UploadKnowledgeDocumentCommand(
            organizationId,
            _tenant.UserId ?? Guid.Empty,
            stream.ToArray(),
            form.File.FileName,
            form.Title,
            form.Language,
            IdempotencyKey()), ct);
        return FromResult(result, accepted => StatusCode(StatusCodes.Status202Accepted, accepted));
    }

    /// <summary>GET .../knowledge/documents/{documentId} (§10.4). ?version= returns that version.</summary>
    [HttpGet("documents/{documentId:guid}")]
    [Authorize(Policy = PermissionCatalog.KnowledgeRead)]
    public async Task<IActionResult> GetDocument(
        Guid organizationId, Guid documentId, [FromQuery] int? version, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new GetKnowledgeDocumentQuery(organizationId, documentId, version), ct);
        return FromResult(result);
    }

    /// <summary>DELETE .../knowledge/documents/{documentId} (§10.6). 204. SQL rows + chunks + Qdrant points + bytes.</summary>
    [HttpDelete("documents/{documentId:guid}")]
    [Authorize(Policy = PermissionCatalog.KnowledgeDelete)]
    public async Task<IActionResult> DeleteDocument(Guid organizationId, Guid documentId, CancellationToken ct)
    {
        var result = await _mediator.Send(new DeleteKnowledgeDocumentCommand(
            organizationId, _tenant.UserId ?? Guid.Empty, documentId), ct);
        return FromResult(result, () => NoContent());
    }

    /// <summary>GET .../knowledge/documents/{documentId}/versions (§10.7). List envelope, newest first.</summary>
    [HttpGet("documents/{documentId:guid}/versions")]
    [Authorize(Policy = PermissionCatalog.KnowledgeVersionsRead)]
    public async Task<IActionResult> ListVersions(Guid organizationId, Guid documentId, CancellationToken ct)
    {
        var result = await _mediator.Send(new ListKnowledgeVersionsQuery(
            organizationId, documentId, PaginationFromQuery()), ct);
        return FromResult(result);
    }

    /// <summary>GET .../knowledge/documents/{documentId}/chunks (§10.8). Citation audit; chunk_index ascending.</summary>
    [HttpGet("documents/{documentId:guid}/chunks")]
    [Authorize(Policy = PermissionCatalog.KnowledgeRead)]
    public async Task<IActionResult> ListChunks(
        Guid organizationId, Guid documentId, [FromQuery] int? version, CancellationToken ct)
    {
        var result = await _mediator.Send(new ListKnowledgeChunksQuery(
            organizationId, documentId, version, PaginationFromQuery()), ct);
        return FromResult(result);
    }

    /// <summary>POST .../knowledge/ask (§10.5). 202 with executionId + conversationId.</summary>
    [HttpPost("ask")]
    [Authorize(Policy = PermissionCatalog.KnowledgeAsk)]
    public async Task<IActionResult> Ask(
        Guid organizationId, [FromBody] KnowledgeAskRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new AskKnowledgeCommand(
            organizationId,
            _tenant.UserId ?? Guid.Empty,
            request.Question,
            request.Language,
            request.DocumentIds,
            request.TopK,
            request.ConversationId,
            IdempotencyKey()), ct);
        return FromResult(result, accepted => StatusCode(StatusCodes.Status202Accepted, accepted));
    }
}

public sealed record KnowledgeAskRequest(
    string Question,
    string? Language,
    IReadOnlyList<Guid>? DocumentIds,
    int? TopK,
    Guid? ConversationId);

/// <summary>multipart/form-data upload body (§10.3): file + language? + title?.
/// A single [FromForm] DTO (instead of separate [FromForm] parameters) so
/// Swashbuckle can describe the file upload in the OpenAPI document —
/// separate [FromForm] IFormFile parameters make swagger.json generation
/// fail. The wire contract is unchanged (same field names).</summary>
public sealed record UploadDocumentForm(
    IFormFile File,
    string? Language,
    string? Title);
