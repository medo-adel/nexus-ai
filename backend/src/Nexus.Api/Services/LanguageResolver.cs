using Microsoft.AspNetCore.Http;
using Nexus.Application.Common.Interfaces;

namespace Nexus.Api.Services;

/// <summary>
/// Effective-language resolution (docs/api/01-rest-api-contracts.md §2):
/// Accept-Language header → user preference → org default → "ar".
/// </summary>
public sealed class LanguageResolver : ILanguageResolver
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ICurrentTenant _tenant;

    public LanguageResolver(IHttpContextAccessor httpContextAccessor, ICurrentTenant tenant)
    {
        _httpContextAccessor = httpContextAccessor;
        _tenant = tenant;
    }

    public string Resolve(string? acceptLanguageHeader)
    {
        return ILanguageResolver.Normalise(acceptLanguageHeader)
            ?? ILanguageResolver.Normalise(_tenant.UserPreferredLanguage)
            ?? ILanguageResolver.Normalise(_tenant.OrganizationDefaultLanguage)
            ?? "ar";
    }
}
