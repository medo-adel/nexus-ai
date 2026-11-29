using Nexus.Domain.Common;

namespace Nexus.Domain.Identity;

/// <summary>
/// Global identity (docs/database/02-entities.md §5.2). One person, potentially
/// a member of several organizations. Contains NO tenant data — no
/// OrganizationId. Org access is via OrganizationMembership only.
/// </summary>
public sealed class User : BaseEntity
{
    /// <summary>Login identifier. Stored lower-cased by the application. Unique.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>ASP.NET Core Identity hash (never plain text, never reversible).</summary>
    public string PasswordHash { get; set; } = string.Empty;

    public string FullName { get; set; } = string.Empty;

    /// <summary>
    /// Per-user language override ("ar" / "en"). Null = use the org default
    /// (docs/database/02-entities.md §5.2). Effective default is "ar".
    /// </summary>
    public string? PreferredLanguage { get; set; }

    public string? Timezone { get; set; }

    /// <summary>False = account disabled (cannot sign in).</summary>
    public bool IsActive { get; set; } = true;

    public bool EmailConfirmed { get; set; }

    public DateTime? LastLoginAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public ICollection<Domain.Organizations.OrganizationMembership> Memberships { get; set; } = new List<Domain.Organizations.OrganizationMembership>();
    public ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();
}
