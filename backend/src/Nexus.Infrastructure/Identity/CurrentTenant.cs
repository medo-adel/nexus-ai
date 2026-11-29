using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Nexus.Application.Common.Interfaces;

namespace Nexus.Infrastructure.Identity;

/// <summary>
/// ICurrentTenant resolved from the JWT claims of the current request
/// (never from a body/header field). No HttpContext (background/design-time)
/// means unauthenticated with no tenant — the DbContext filters then fail
/// closed. Also usable as a test double via StaticCurrentTenant.
/// </summary>
public sealed class HttpContextCurrentTenant : ICurrentTenant
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public HttpContextCurrentTenant(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    private ClaimsPrincipal? User => _httpContextAccessor.HttpContext?.User;

    public Guid? UserId => TryGuid(FindFirstValue(JwtClaimNames.UserId) ?? FindFirstValue(ClaimTypes.NameIdentifier));

    public Guid? OrganizationId => TryGuid(FindFirstValue(JwtClaimNames.OrganizationId));

    public string? Email => FindFirstValue(JwtClaimNames.Email) ?? FindFirstValue(ClaimTypes.Email);

    public IReadOnlyList<string> Roles => Claims(JwtClaimNames.Role, ClaimTypes.Role);

    public IReadOnlyList<string> Permissions => Claims(JwtClaimNames.Permission);

    public string? OrganizationDefaultLanguage => FindFirstValue(JwtClaimNames.OrganizationLanguage);

    public string? UserPreferredLanguage => FindFirstValue(JwtClaimNames.UserLanguage);

    public bool IsAuthenticated => User?.Identity?.IsAuthenticated == true;

    public bool HasPermission(string permission)
    {
        return Permissions.Contains("*", StringComparer.Ordinal)
            || Permissions.Contains(permission, StringComparer.Ordinal);
    }

    private string? FindFirstValue(string type)
    {
        return User?.FindFirst(type)?.Value;
    }

    private IReadOnlyList<string> Claims(params string[] types)
    {
        var user = User;
        if (user is null)
        {
            return Array.Empty<string>();
        }

        return user.FindAll(c => types.Contains(c.Type, StringComparer.Ordinal))
            .Select(c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static Guid? TryGuid(string? value)
    {
        return Guid.TryParse(value, out var guid) ? guid : null;
    }
}

/// <summary>
/// Test/maintenance implementation of ICurrentTenant with fixed values.
/// Used by the isolation tests to build a DbContext scoped to Org A or B.
/// </summary>
public sealed class StaticCurrentTenant : ICurrentTenant
{
    public StaticCurrentTenant(
        Guid? userId = null,
        Guid? organizationId = null,
        IReadOnlyList<string>? roles = null,
        IReadOnlyList<string>? permissions = null,
        string? email = null)
    {
        UserId = userId;
        OrganizationId = organizationId;
        Roles = roles ?? Array.Empty<string>();
        Permissions = permissions ?? Array.Empty<string>();
        Email = email;
    }

    public Guid? UserId { get; }
    public Guid? OrganizationId { get; }
    public string? Email { get; }
    public IReadOnlyList<string> Roles { get; }
    public IReadOnlyList<string> Permissions { get; }
    public string? OrganizationDefaultLanguage => "ar";
    public string? UserPreferredLanguage => null;
    public bool IsAuthenticated => UserId.HasValue;

    public bool HasPermission(string permission)
    {
        return Permissions.Contains("*", StringComparer.Ordinal)
            || Permissions.Contains(permission, StringComparer.Ordinal);
    }
}
