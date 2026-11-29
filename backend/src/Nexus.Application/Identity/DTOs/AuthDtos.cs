namespace Nexus.Application.Identity.DTOs;

/// <summary>User object (docs/api/01-rest-api-contracts.md §4.1). No tokens here.</summary>
public sealed record UserDto(
    Guid Id,
    string Email,
    string FullName,
    Guid OrganizationId,
    string Role,
    string Language,
    DateTime CreatedAt);

/// <summary>Login / refresh / org-sign-up token response (§4.1).</summary>
public sealed record AuthResponseDto(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt,
    UserDto User);
