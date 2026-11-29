namespace Nexus.Application.Organizations.DTOs;

/// <summary>Organization object (docs/api/01-rest-api-contracts.md §5.2).</summary>
public sealed record OrganizationSettingsDto(
    string ApprovalApproverRole,
    int ApprovalExpiryHours,
    string DefaultAgentModel,
    string EmbeddingModel);

public sealed record OrganizationDto(
    Guid Id,
    string Name,
    string Slug,
    string DefaultLanguage,
    string Timezone,
    string Status,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    OrganizationSettingsDto Settings);
