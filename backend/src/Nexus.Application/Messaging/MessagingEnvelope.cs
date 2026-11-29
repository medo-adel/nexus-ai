using System.Text.Json;

namespace Nexus.Application.Messaging;

/// <summary>
/// RabbitMQ envelope builders (docs/api/02-messaging-contracts.md §3).
/// Events go to nexus.events, commands to nexus.commands. The payload is
/// UTF-8 JSON, never contains secrets, and always carries organizationId
/// (set by the producer from the authenticated context, never from an
/// untrusted payload field).
/// </summary>
public static class MessagingEnvelope
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string BuildEvent(
        string eventType,
        Guid organizationId,
        Guid? executionId,
        Guid? userId,
        object data,
        string? correlationId = null,
        Guid? workflowId = null,
        string actorId = "system",
        string actorType = "system")
    {
        var envelope = new Dictionary<string, object?>
        {
            ["eventId"] = Guid.NewGuid().ToString(),
            ["eventType"] = eventType,
            ["version"] = 1,
            ["timestamp"] = DateTime.UtcNow.ToString("o"),
            ["organizationId"] = organizationId.ToString(),
            ["executionId"] = executionId?.ToString(),
            ["workflowId"] = workflowId?.ToString(),
            ["userId"] = userId?.ToString(),
            ["correlationId"] = correlationId ?? Guid.NewGuid().ToString(),
            ["actorId"] = actorId,
            ["actorType"] = actorType,
            ["data"] = data,
        };
        return JsonSerializer.Serialize(envelope, JsonOptions);
    }

    public static string BuildCommand(
        string commandType,
        Guid organizationId,
        Guid executionId,
        Guid? userId,
        object data,
        string? correlationId = null,
        string? idempotencyKey = null,
        Guid? workflowId = null)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["commandId"] = Guid.NewGuid().ToString(),
            ["commandType"] = commandType,
            ["version"] = 1,
            ["timestamp"] = DateTime.UtcNow.ToString("o"),
            ["organizationId"] = organizationId.ToString(),
            ["executionId"] = executionId.ToString(),
            ["workflowId"] = workflowId?.ToString(),
            ["userId"] = userId?.ToString(),
            ["correlationId"] = correlationId ?? Guid.NewGuid().ToString(),
            ["idempotencyKey"] = idempotencyKey,
            ["data"] = data,
        };
        return JsonSerializer.Serialize(envelope, JsonOptions);
    }

    /// <summary>
    /// Command envelope for commands with no execution (Phase 5:
    /// <c>document.ingest</c>). The envelope carries no executionId —
    /// the consumer keys on documentId instead.
    /// </summary>
    public static string BuildDocumentCommand(
        string commandType,
        Guid organizationId,
        Guid? userId,
        object data,
        string? correlationId = null,
        string? idempotencyKey = null)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["commandId"] = Guid.NewGuid().ToString(),
            ["commandType"] = commandType,
            ["version"] = 1,
            ["timestamp"] = DateTime.UtcNow.ToString("o"),
            ["organizationId"] = organizationId.ToString(),
            ["executionId"] = null,
            ["workflowId"] = null,
            ["userId"] = userId?.ToString(),
            ["correlationId"] = correlationId ?? Guid.NewGuid().ToString(),
            ["idempotencyKey"] = idempotencyKey,
            ["data"] = data,
        };
        return JsonSerializer.Serialize(envelope, JsonOptions);
    }
}
