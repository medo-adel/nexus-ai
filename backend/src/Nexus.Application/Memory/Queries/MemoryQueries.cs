using System.Text.Json;
using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Common.Services;
using Nexus.Domain.Authorization;
using Nexus.Domain.Memory;

namespace Nexus.Application.Memory.Queries;

/// <summary>
/// Conversations (contract §11.2–11.4): a Member sees only their own;
/// Admin/Owner see all. filter userId: narrows further (Admin/Owner only).
/// </summary>
public sealed record ListConversationsQuery(
    Guid OrganizationId,
    Guid UserId,
    PaginationRequest Pagination) : IRequest<PagedResult<ConversationDto>>;

public sealed class ListConversationsQueryHandler
    : IRequestHandler<ListConversationsQuery, PagedResult<ConversationDto>>
{
    private readonly IRepository<Conversation> _conversations;
    private readonly IOrgAccessService _orgAccess;

    public ListConversationsQueryHandler(
        IRepository<Conversation> conversations,
        IOrgAccessService orgAccess)
    {
        _conversations = conversations;
        _orgAccess = orgAccess;
    }

    public async Task<PagedResult<ConversationDto>> Handle(
        ListConversationsQuery request, CancellationToken ct)
    {
        var roleNames = await _orgAccess.GetRoleNamesAsync(request.UserId, request.OrganizationId, ct);
        var canAccessAll = roleNames.Contains(RoleNames.Owner) || roleNames.Contains(RoleNames.Admin);
        var filterUserId = FilterValue(request.Pagination.Filter, "userId");
        Guid.TryParse(filterUserId, out var filterUserGuid);

        var pagination = request.Pagination;
        var page = await _conversations.ListAsync(
            c => c.OrganizationId == request.OrganizationId
                && (canAccessAll
                    ? (filterUserGuid == Guid.Empty || c.UserId == filterUserGuid)
                    : c.UserId == request.UserId),
            pagination.SafePage, pagination.SafePageSize,
            orderBy: q => q.OrderByDescending(c => c.UpdatedAt ?? c.CreatedAt),
            cancellationToken: ct);

        return new PagedResult<ConversationDto>
        {
            Items = page.Items.Select(c => MemoryMapper.ToDto(c)).ToList(),
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        };
    }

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

/// <summary>Get one conversation with its messages (contract §11.3). Owner or Admin/Owner only.</summary>
public sealed record GetConversationQuery(
    Guid OrganizationId,
    Guid UserId,
    Guid ConversationId) : IRequest<Result<ConversationDto>>;

public sealed class GetConversationQueryHandler
    : IRequestHandler<GetConversationQuery, Result<ConversationDto>>
{
    private readonly IRepository<Conversation> _conversations;
    private readonly IRepository<ConversationMessage> _messages;
    private readonly IOrgAccessService _orgAccess;

    public GetConversationQueryHandler(
        IRepository<Conversation> conversations,
        IRepository<ConversationMessage> messages,
        IOrgAccessService orgAccess)
    {
        _conversations = conversations;
        _messages = messages;
        _orgAccess = orgAccess;
    }

    public async Task<Result<ConversationDto>> Handle(GetConversationQuery request, CancellationToken ct)
    {
        var conversation = await _conversations.GetByIdAsync(request.ConversationId, ct);
        if (conversation is null)
        {
            return Result<ConversationDto>.NotFound("Conversation not found.");
        }

        var roleNames = await _orgAccess.GetRoleNamesAsync(request.UserId, request.OrganizationId, ct);
        var canAccessAll = roleNames.Contains(RoleNames.Owner) || roleNames.Contains(RoleNames.Admin);
        if (conversation.UserId != request.UserId && !canAccessAll)
        {
            return Result<ConversationDto>.Forbidden("You do not own this conversation.");
        }

        var messages = await _messages.ListAsync(
            m => m.OrganizationId == request.OrganizationId && m.ConversationId == conversation.Id,
            1, 100, orderBy: q => q.OrderBy(m => m.CreatedAt), cancellationToken: ct);
        conversation.Messages = messages.Items.ToList();

        return Result<ConversationDto>.Success(MemoryMapper.ToDto(conversation, includeMessages: true));
    }
}

/// <summary>Delete a conversation (contract §11.4). Own or Admin/Owner. Executions are NOT deleted.</summary>
public sealed record DeleteConversationCommand(
    Guid OrganizationId,
    Guid UserId,
    Guid ConversationId) : IRequest<Result>;

public sealed class DeleteConversationCommandHandler
    : IRequestHandler<DeleteConversationCommand, Result>
{
    private readonly IRepository<Conversation> _conversations;
    private readonly IRepository<ConversationMessage> _messages;
    private readonly IOrgAccessService _orgAccess;
    private readonly IAuditLogWriter _audit;

    public DeleteConversationCommandHandler(
        IRepository<Conversation> conversations,
        IRepository<ConversationMessage> messages,
        IOrgAccessService orgAccess,
        IAuditLogWriter audit)
    {
        _conversations = conversations;
        _messages = messages;
        _orgAccess = orgAccess;
        _audit = audit;
    }

    public async Task<Result> Handle(DeleteConversationCommand request, CancellationToken ct)
    {
        var conversation = await _conversations.GetByIdAsync(request.ConversationId, ct);
        if (conversation is null)
        {
            return Result.NotFound("Conversation not found.");
        }

        var roleNames = await _orgAccess.GetRoleNamesAsync(request.UserId, request.OrganizationId, ct);
        var canAccessAll = roleNames.Contains(RoleNames.Owner) || roleNames.Contains(RoleNames.Admin);
        if (conversation.UserId != request.UserId && !canAccessAll)
        {
            return Result.Forbidden("You do not own this conversation.");
        }

        var messages = await _messages.ListAsync(
            m => m.OrganizationId == request.OrganizationId && m.ConversationId == conversation.Id,
            1, 100, cancellationToken: ct);
        foreach (var message in messages.Items)
        {
            _messages.Remove(message);
        }

        conversation.IsDeleted = true;
        conversation.DeletedAt = DateTime.UtcNow;
        conversation.UpdatedAt = DateTime.UtcNow;
        conversation.UpdatedBy = request.UserId;
        _conversations.Update(conversation);
        await _conversations.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "conversation.deleted", request.OrganizationId, request.UserId,
            entityType: "Conversation", entityId: conversation.Id,
            detailsJson: JsonSerializer.Serialize(new { messages = messages.Items.Count }),
            cancellationToken: ct);

        return Result.Success();
    }
}

/// <summary>
/// List memory entries (contract §11.5). Filters: type: (long_term,
/// episodic, semantic — contract snake_case), userId:. Members see
/// their own user-scope entries + org-scope entries; Admin/Owner all.
/// </summary>
public sealed record ListMemoryEntriesQuery(
    Guid OrganizationId,
    Guid UserId,
    PaginationRequest Pagination) : IRequest<PagedResult<MemoryEntryDto>>;

public sealed class ListMemoryEntriesQueryHandler
    : IRequestHandler<ListMemoryEntriesQuery, PagedResult<MemoryEntryDto>>
{
    private readonly IRepository<Nexus.Domain.Memory.Memory> _memories;
    private readonly IOrgAccessService _orgAccess;

    public ListMemoryEntriesQueryHandler(
        IRepository<Nexus.Domain.Memory.Memory> memories,
        IOrgAccessService orgAccess)
    {
        _memories = memories;
        _orgAccess = orgAccess;
    }

    public async Task<PagedResult<MemoryEntryDto>> Handle(
        ListMemoryEntriesQuery request, CancellationToken ct)
    {
        var roleNames = await _orgAccess.GetRoleNamesAsync(request.UserId, request.OrganizationId, ct);
        var canAccessAll = roleNames.Contains(RoleNames.Owner) || roleNames.Contains(RoleNames.Admin);
        var typeFilter = FilterValue(request.Pagination.Filter, "type");
        var storedType = typeFilter is null ? null : TypeFromContract(typeFilter);
        var filterUserId = FilterValue(request.Pagination.Filter, "userId");
        Guid.TryParse(filterUserId, out var filterUserGuid);

        var pagination = request.Pagination;
        var page = await _memories.ListAsync(
            m => m.OrganizationId == request.OrganizationId
                && (storedType == null || m.MemoryType == storedType)
                && (canAccessAll
                    ? (filterUserGuid == Guid.Empty || m.UserId == filterUserGuid)
                    : (m.Scope == MemoryScopes.Organization || m.UserId == request.UserId)),
            pagination.SafePage, pagination.SafePageSize,
            orderBy: q => q.OrderByDescending(m => m.CreatedAt),
            cancellationToken: ct);

        return new PagedResult<MemoryEntryDto>
        {
            Items = page.Items.Select(MemoryMapper.ToDto).ToList(),
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        };
    }

    private static string? TypeFromContract(string type) => type.ToLowerInvariant() switch
    {
        "long_term" => MemoryTypes.LongTerm,
        "episodic" => MemoryTypes.Episodic,
        "semantic" => MemoryTypes.Semantic,
        "conversation" => MemoryTypes.Conversation,
        "working" => MemoryTypes.Working,
        "org_knowledge" => MemoryTypes.OrgKnowledge,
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

/// <summary>Delete one memory entry (contract §11.6). Own user-scope entry or Admin/Owner.</summary>
public sealed record DeleteMemoryEntryCommand(
    Guid OrganizationId,
    Guid UserId,
    Guid MemoryId) : IRequest<Result>;

public sealed class DeleteMemoryEntryCommandHandler
    : IRequestHandler<DeleteMemoryEntryCommand, Result>
{
    private readonly IRepository<Nexus.Domain.Memory.Memory> _memories;
    private readonly IOrgAccessService _orgAccess;
    private readonly IAuditLogWriter _audit;

    public DeleteMemoryEntryCommandHandler(
        IRepository<Nexus.Domain.Memory.Memory> memories,
        IOrgAccessService orgAccess,
        IAuditLogWriter audit)
    {
        _memories = memories;
        _orgAccess = orgAccess;
        _audit = audit;
    }

    public async Task<Result> Handle(DeleteMemoryEntryCommand request, CancellationToken ct)
    {
        var memory = await _memories.GetByIdAsync(request.MemoryId, ct);
        if (memory is null)
        {
            return Result.NotFound("Memory entry not found.");
        }

        var roleNames = await _orgAccess.GetRoleNamesAsync(request.UserId, request.OrganizationId, ct);
        var canAccessAll = roleNames.Contains(RoleNames.Owner) || roleNames.Contains(RoleNames.Admin);
        if (!canAccessAll && memory.Scope == MemoryScopes.User && memory.UserId != request.UserId)
        {
            return Result.Forbidden("You do not own this memory entry.");
        }

        if (!canAccessAll && memory.Scope == MemoryScopes.Organization)
        {
            // Org-scope entries are shared knowledge: only Admin/Owner delete.
            return Result.Forbidden("Only an admin can delete organization memory.");
        }

        memory.IsDeleted = true;
        memory.DeletedAt = DateTime.UtcNow;
        memory.UpdatedAt = DateTime.UtcNow;
        memory.UpdatedBy = request.UserId;
        _memories.Update(memory);
        await _memories.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "memory.deleted", request.OrganizationId, request.UserId,
            entityType: "Memory", entityId: memory.Id,
            detailsJson: JsonSerializer.Serialize(new { memoryType = memory.MemoryType, scope = memory.Scope }),
            cancellationToken: ct);

        return Result.Success();
    }
}
