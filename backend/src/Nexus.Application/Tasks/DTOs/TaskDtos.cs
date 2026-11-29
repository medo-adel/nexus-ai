namespace Nexus.Application.Tasks.DTOs;

/// <summary>Task DTO (contract §12.1).</summary>
public sealed record TaskDto(
    Guid Id,
    Guid OrganizationId,
    string Title,
    string? Description,
    string Status,
    string Priority,
    string? AssigneeId,
    string CreatedBy,
    Guid? ExecutionId,
    Guid? WorkflowId,
    DateTime? DueAt,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    DateTime? CompletedAt);

/// <summary>Request model for create (contract §12.3). createdBy is server-side only.</summary>
public sealed record TaskCreateModel(
    string Title,
    string? Description,
    string? Priority,
    Guid? AssigneeId,
    Guid? WorkflowId,
    DateTime? DueAt);

/// <summary>Request model for PATCH (contract §12.5).</summary>
public sealed record TaskPatchModel(
    string? Title,
    string? Description,
    string? Status,
    string? Priority,
    DateTime? DueAt);

public static class TaskMapper
{
    public static TaskDto ToDto(Nexus.Domain.Workflows.Task task, Guid? executionId = null) => new(
        task.Id,
        task.OrganizationId,
        task.Title,
        task.Description,
        Nexus.Domain.Workflows.TaskStatuses.ToContractName(task.Status),
        Nexus.Domain.Workflows.TaskPriorities.ToContractName(task.Priority),
        task.AssignedTo?.ToString(),
        task.CreatedByName,
        executionId,
        task.WorkflowId,
        task.DueAt,
        task.CreatedAt,
        task.UpdatedAt,
        task.CompletedAt);
}
