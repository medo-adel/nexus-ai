namespace Nexus.Application.Approvals.DTOs;

/// <summary>Approval object (contract §13.2). Statuses/decisions are the lowercase contract names.</summary>
public sealed record ApprovalDto(
    Guid Id,
    Guid OrganizationId,
    Guid ExecutionId,
    Guid? WorkflowId,
    string? StepId,
    string? StepName,
    string? AgentType,
    string Status,
    string RequestedBy,
    DateTime RequestedAt,
    DateTime ExpiresAt,
    Guid? DecidedBy,
    DateTime? DecidedAt,
    string? Decision,
    string? Comment,
    ApprovalPayloadDto Payload,
    ApprovalModificationDto? ModificationRequest,
    string ApprovalKind = "standard",
    int RequiredApprovals = 1,
    int ApprovalsReceived = 0);

public sealed record ApprovalPayloadDto(string Summary, object? Details, object? Artifact);

public sealed record ApprovalModificationDto(string Comment, string? RequestedChanges);

/// <summary>Per-approval audit entry (contract §13.6).</summary>
public sealed record ApprovalAuditDto(
    Guid Id,
    Guid ApprovalId,
    Guid? ActorId,
    string? ActorRole,
    string Action,
    string? Comment,
    DateTime CreatedAt);
