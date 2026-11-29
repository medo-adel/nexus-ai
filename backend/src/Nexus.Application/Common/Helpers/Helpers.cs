using System.Text;

namespace Nexus.Application.Common.Helpers;

/// <summary>URL-safe organization slug from a display name (lowercase, hyphens).</summary>
public static class SlugHelper
{
    public static string FromName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "org";
        }

        var builder = new StringBuilder();
        var lastWasHyphen = true; // trims leading hyphens
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(ch);
                lastWasHyphen = false;
            }
            else if (!lastWasHyphen)
            {
                builder.Append('-');
                lastWasHyphen = true;
            }
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
        {
            return "org";
        }

        return slug.Length > 100 ? slug[..100].TrimEnd('-') : slug;
    }
}

/// <summary>
/// Password policy (Phase 3 decision — Phase 1 left the policy open, see
/// docs/api/01-rest-api-contracts.md §18 item 3): minimum 8 characters,
/// at least one letter and one digit. No complexity theatre beyond that.
/// </summary>
public static class PasswordPolicy
{
    public const int MinimumLength = 8;

    public static bool IsValid(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinimumLength)
        {
            return false;
        }

        return password.Any(char.IsLetter) && password.Any(char.IsDigit);
    }

    public const string Description =
        "Password must be at least 8 characters long and contain at least one letter and one digit.";
}
