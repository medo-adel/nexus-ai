namespace Nexus.Infrastructure.Identity;

/// <summary>
/// JWT settings. Secret comes ONLY from the environment (NEXUS_JWT_SECRET) —
/// never from appsettings.json, never committed. Issuer/audience/lifetime have
/// safe defaults in appsettings.json and may be overridden by env.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Nexus:Jwt";

    /// <summary>From NEXUS_JWT_SECRET. Minimum 32 characters (256-bit key).</summary>
    public string Secret { get; set; } = string.Empty;

    public string Issuer { get; set; } = "nexus-ai";
    public string Audience { get; set; } = "nexus-ai";

    /// <summary>Access-token lifetime in minutes. Default 15.</summary>
    public int AccessTokenMinutes { get; set; } = 15;
}

/// <summary>JWT claim names (short names; RoleClaimType="role" is configured in Program.cs).</summary>
public static class JwtClaimNames
{
    public const string UserId = "sub";
    public const string Email = "email";
    public const string OrganizationId = "organization_id";
    public const string Role = "role";
    public const string Permission = "permission";
    public const string OrganizationLanguage = "org_lang";
    public const string UserLanguage = "user_lang";
}
