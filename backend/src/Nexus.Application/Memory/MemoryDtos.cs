using Nexus.Domain.Memory;

namespace Nexus.Application.Memory;

/// <summary>DTOs for conversations + memory entries (contract §11).</summary>

public sealed record ConversationMessageDto(
    Guid Id,
    string Role,
    string Content,
    Guid? ExecutionId,
    IReadOnlyList<object>? Citations,
    DateTime CreatedAt);

public sealed record ConversationDto(
    Guid Id,
    Guid OrganizationId,
    Guid UserId,
    string? Title,
    string Language,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    IReadOnlyList<ConversationMessageDto>? Messages);

public sealed record MemoryEntryDto(
    Guid Id,
    Guid OrganizationId,
    Guid? UserId,
    string MemoryType,
    string Scope,
    string? Title,
    string ContentText,
    decimal? RelevanceScore,
    Guid? SourceExecutionId,
    Guid? SourceDocumentId,
    DateTime? ExpiresAt,
    DateTime CreatedAt);

public static class MemoryMapper
{
    public static ConversationDto ToDto(Conversation conversation, bool includeMessages = false) => new(
        conversation.Id,
        conversation.OrganizationId,
        conversation.UserId,
        conversation.Title,
        conversation.Language,
        conversation.CreatedAt,
        conversation.UpdatedAt,
        includeMessages
            ? conversation.Messages
                .OrderBy(m => m.CreatedAt)
                .Select(m => new ConversationMessageDto(
                    m.Id,
                    m.Role,
                    m.Content,
                    m.ExecutionId,
                    ParseCitations(m.CitationsJson),
                    m.CreatedAt))
                .ToList()
            : null);

    public static MemoryEntryDto ToDto(Nexus.Domain.Memory.Memory memory) => new(
        memory.Id,
        memory.OrganizationId,
        memory.UserId,
        memory.MemoryType,
        memory.Scope,
        memory.Title,
        memory.ContentText,
        memory.RelevanceScore,
        memory.SourceExecutionId,
        memory.SourceDocumentId,
        memory.ExpiresAt,
        memory.CreatedAt);

    private static IReadOnlyList<object>? ParseCitations(string? citationsJson)
    {
        if (string.IsNullOrWhiteSpace(citationsJson))
        {
            return null;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(citationsJson);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().Select(e => (object)e.Clone()).ToList()
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
