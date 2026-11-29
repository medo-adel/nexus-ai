namespace Nexus.Application.Common.Interfaces;

/// <summary>
/// Resolves the effective language for a response (docs/api/01-rest-api-contracts.md §2):
/// Accept-Language header → user preference → org default → "ar".
/// Only "ar" and "en" are supported; anything else falls through to the next source.
/// </summary>
public interface ILanguageResolver
{
    /// <summary>Resolves "ar" or "en" for the current request.</summary>
    string Resolve(string? acceptLanguageHeader);

    /// <summary>Normalises a raw language value to "ar"/"en" or null when unsupported.</summary>
    static string? Normalise(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        // Accept-Language may be "ar-EG,ar;q=0.9,en;q=0.8" — take the first tag.
        var first = value.Split(',')[0].Trim().Split(';')[0].Trim().ToLowerInvariant();
        if (first.StartsWith("ar", StringComparison.Ordinal))
        {
            return "ar";
        }

        if (first.StartsWith("en", StringComparison.Ordinal))
        {
            return "en";
        }

        return null;
    }
}
