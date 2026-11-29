namespace Nexus.Application.Organizations.Users.DTOs;

/// <summary>Invitation response (§5.7). Email delivery / accept flow is out of
/// scope for the v1 contract beyond this response.</summary>
public sealed record InvitationDto(
    Guid InvitationId,
    string Email,
    string Role,
    string Status,
    DateTime ExpiresAt,
    DateTime CreatedAt);
