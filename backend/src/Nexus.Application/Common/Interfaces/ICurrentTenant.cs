namespace Nexus.Application.Common.Interfaces;

/// <summary>
/// The tenant + identity context of the current request, resolved from the
/// authenticated JWT claims (never from a request body or header).
/// </summary>
public interface ICurrentTenant
{
    Guid? UserId { get; }
    Guid? OrganizationId { get; }
    string? Email { get; }
    IReadOnlyList<string> Roles { get; }
    IReadOnlyList<string> Permissions { get; }

    /// <summary>Organization default language from the token ("ar" / "en").</summary>
    string? OrganizationDefaultLanguage { get; }

    /// <summary>User language override from the token ("ar" / "en"), if set.</summary>
    string? UserPreferredLanguage { get; }

    bool IsAuthenticated { get; }

    /// <summary>True when the user holds the permission (or is Owner with "*").</summary>
    bool HasPermission(string permission);
}
