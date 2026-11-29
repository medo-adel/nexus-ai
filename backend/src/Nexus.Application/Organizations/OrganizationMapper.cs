using Nexus.Application.Common.Helpers;

namespace Nexus.Application.Organizations;

/// <summary>Shared mapping + settings for organizations (approval defaults are locked: single approver = Owner, 24h expiry).</summary>
public static class OrganizationMapper
{
    public static DTOs.OrganizationDto ToDto(Domain.Organizations.Organization org) => new(
        org.Id,
        org.Name,
        org.Slug,
        org.DefaultLanguage,
        org.Timezone,
        org.Status,
        org.CreatedAt,
        org.UpdatedAt,
        new DTOs.OrganizationSettingsDto(
            ApprovalApproverRole: "Owner",
            ApprovalExpiryHours: 24,
            DefaultAgentModel: "qwen2.5-coder:7b",
            EmbeddingModel: "nomic-embed-text:latest"));

    /// <summary>Default language resolution for an org create request.</summary>
    public static string ResolveLanguage(string? requested) =>
        requested is "ar" or "en" ? requested : "ar";
}
