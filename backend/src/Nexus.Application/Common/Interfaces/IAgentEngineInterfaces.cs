namespace Nexus.Application.Common.Interfaces;

/// <summary>Seeds the nine system agents + default configs + default tool grants for one org.</summary>
public interface IAgentSeeder
{
    Task SeedAgentsAsync(Guid organizationId, Guid? createdBy, CancellationToken ct = default);
}

/// <summary>Publishes execution commands / domain events reliably (outbox-backed).</summary>
public interface IExecutionCommandPublisher
{
    /// <summary>
    /// Enqueues a message for publishing. Commands go to nexus.commands,
    /// events to nexus.events (default). The row is written in the caller's
    /// SaveChanges; the OutboxRelay publishes it afterwards.
    /// </summary>
    Task PublishAsync(
        string routingKey,
        string payloadJson,
        Guid? organizationId,
        string exchange = "nexus.events",
        CancellationToken ct = default);
}

/// <summary>Internal AI service client (docs: POST /executions, GET /executions/{id}, POST .../cancel, POST .../resume-approval).</summary>
public interface IAiServiceClient
{
    Task<bool> CancelExecutionAsync(Guid executionId, CancellationToken ct = default);

    /// <summary>
    /// (Re)starts an execution in the AI service with the given id.
    /// Used by retry: the AI service's retry command only marks its
    /// record queued, it does not restart the graph, so .NET re-issues
    /// the run here (same execution id; the run restarts from the start
    /// in Phase 4 — checkpoint-resume retry is a Phase 6 item).
    /// </summary>
    Task<bool> StartExecutionAsync(
        Guid executionId,
        Guid organizationId,
        Guid userId,
        string task,
        string language = "ar",
        string? inputJson = null,
        CancellationToken ct = default);

    Task<bool> ResumeApprovalAsync(
        Guid executionId, Guid approvalId, string decision, string? comment,
        Guid? approverUserId = null,
        int? approvalsReceivedCount = null,
        CancellationToken ct = default);

    /// <summary>
    /// Phase 6 (ADR-012): resumes a FAILED execution from its last
    /// checkpoint (the failed step) via POST /executions/{id}/retry.
    /// Returns false when the AI service has no checkpoint for the run
    /// (or is unreachable) — the caller then falls back to a from-start
    /// re-issue. A false because the run is already running is also
    /// possible; callers must check the run status before falling back.
    /// </summary>
    Task<bool> RetryFromCheckpointAsync(Guid executionId, CancellationToken ct = default);

    /// <summary>
    /// Phase 6: applies an approval expiry outcome via
    /// POST /executions/{id}/expire-approval (Cancel | Pause).
    /// </summary>
    Task<bool> ExpireApprovalAsync(Guid executionId, string outcome, CancellationToken ct = default);

    Task<AiServiceExecutionStatus?> GetExecutionStatusAsync(Guid executionId, CancellationToken ct = default);

    /// <summary>
    /// Deletes one document version's Qdrant points (Phase 5: a superseded
    /// version's chunks must never be mixed into answers). Internal route
    /// DELETE /knowledge/documents/{id}/versions/{version}/points.
    /// </summary>
    Task<bool> DeleteVersionPointsAsync(
        Guid organizationId, Guid documentId, int version, CancellationToken ct = default);
}

/// <summary>Minimal AI-service execution status (internal contract).</summary>
public sealed record AiServiceExecutionStatus(
    string Status,
    string? CurrentAgent,
    string? Error,
    IReadOnlyList<AiServiceStepStatus> Steps);

public sealed record AiServiceStepStatus(
    string AgentType,
    string Status,
    string? ErrorCode,
    string? ErrorMessage,
    int PromptTokens,
    int CompletionTokens);

/// <summary>Real-time fan-out to SignalR hubs (implemented in the Api project).</summary>
public interface IRealtimeNotifier
{
    Task ExecutionStatusChangedAsync(Guid organizationId, Guid executionId, string status, string? currentAgentType, CancellationToken ct = default);
    Task StepCompletedAsync(Guid organizationId, Guid executionId, object stepPayload, CancellationToken ct = default);
    Task StepFailedAsync(Guid organizationId, Guid executionId, object stepPayload, CancellationToken ct = default);
    Task ExecutionCompletedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default);
    Task ExecutionFailedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default);
    Task ApprovalRequestedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default);
    Task ApprovalDecidedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default);
    Task ApprovalExpiredAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default);

    /// <summary>Phase 5: a knowledge document changed ingestion status (indexed/failed).</summary>
    Task DocumentStatusChangedAsync(Guid organizationId, Guid documentId, string status, object payload, CancellationToken ct = default);
}
