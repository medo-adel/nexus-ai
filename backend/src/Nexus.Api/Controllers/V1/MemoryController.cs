using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Memory.Queries;
using Nexus.Domain.Authorization;

namespace Nexus.Api.Controllers.V1;

/// <summary>
/// Conversations + memory entries (docs/api/01-rest-api-contracts.md
/// §11). Conversations are the user-visible form of conversation
/// memory; memory entries expose long-term / episodic / semantic
/// memory for read/delete.
/// </summary>
[Route("api/v1/organizations/{organizationId:guid}")]
public sealed class MemoryController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public MemoryController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    /// <summary>GET .../conversations (§11.2). Member: own only. Admin/Owner: all. Filter userId:.</summary>
    [HttpGet("conversations")]
    [Authorize(Policy = PermissionCatalog.MemoryRead)]
    public async Task<IActionResult> ListConversations(Guid organizationId, CancellationToken ct)
    {
        var result = await _mediator.Send(new ListConversationsQuery(
            organizationId, _tenant.UserId ?? Guid.Empty, PaginationFromQuery()), ct);
        return Ok(result);
    }

    /// <summary>GET .../conversations/{conversationId} (§11.3). With messages. Owner or Admin/Owner.</summary>
    [HttpGet("conversations/{conversationId:guid}")]
    [Authorize(Policy = PermissionCatalog.MemoryRead)]
    public async Task<IActionResult> GetConversation(Guid organizationId, Guid conversationId, CancellationToken ct)
    {
        var result = await _mediator.Send(new GetConversationQuery(
            organizationId, _tenant.UserId ?? Guid.Empty, conversationId), ct);
        return FromResult(result);
    }

    /// <summary>DELETE .../conversations/{conversationId} (§11.4). 204. Executions are NOT deleted.</summary>
    [HttpDelete("conversations/{conversationId:guid}")]
    [Authorize(Policy = PermissionCatalog.MemoryDelete)]
    public async Task<IActionResult> DeleteConversation(Guid organizationId, Guid conversationId, CancellationToken ct)
    {
        var result = await _mediator.Send(new DeleteConversationCommand(
            organizationId, _tenant.UserId ?? Guid.Empty, conversationId), ct);
        return FromResult(result, () => NoContent());
    }

    /// <summary>GET .../memory/entries (§11.5). Filters: type:, userId:.</summary>
    [HttpGet("memory/entries")]
    [Authorize(Policy = PermissionCatalog.MemoryRead)]
    public async Task<IActionResult> ListMemoryEntries(Guid organizationId, CancellationToken ct)
    {
        var result = await _mediator.Send(new ListMemoryEntriesQuery(
            organizationId, _tenant.UserId ?? Guid.Empty, PaginationFromQuery()), ct);
        return Ok(result);
    }

    /// <summary>DELETE .../memory/entries/{entryId} (§11.6). 204.</summary>
    [HttpDelete("memory/entries/{entryId:guid}")]
    [Authorize(Policy = PermissionCatalog.MemoryDelete)]
    public async Task<IActionResult> DeleteMemoryEntry(Guid organizationId, Guid entryId, CancellationToken ct)
    {
        var result = await _mediator.Send(new DeleteMemoryEntryCommand(
            organizationId, _tenant.UserId ?? Guid.Empty, entryId), ct);
        return FromResult(result, () => NoContent());
    }
}
