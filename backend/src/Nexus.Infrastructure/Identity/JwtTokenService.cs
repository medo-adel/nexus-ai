using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Identity;

namespace Nexus.Infrastructure.Identity;

/// <summary>
/// JWT access-token creation (docs/api/01-rest-api-contracts.md §3.1).
/// The token carries userId, organizationId, email, roles, permissions
/// (the permission strings from §3.3) and the language claims used for
/// Accept-Language resolution. Short-lived (default 15 minutes).
/// </summary>
public sealed class JwtTokenService : IJwtTokenService
{
    private readonly JwtOptions _options;
    private readonly SigningCredentials _signingCredentials;

    public JwtTokenService(IOptions<JwtOptions> options)
    {
        _options = options.Value;
        if (string.IsNullOrWhiteSpace(_options.Secret) || _options.Secret.Length < 32)
        {
            throw new InvalidOperationException(
                "NEXUS_JWT_SECRET must be set to at least 32 characters. " +
                "Set it in .env (see infrastructure/env/.env.example).");
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.Secret));
        _signingCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
    }

    public (string Token, DateTime ExpiresAtUtc) CreateAccessToken(
        User user,
        Guid organizationId,
        IReadOnlyList<string> roles,
        IReadOnlyList<string> permissions,
        string organizationDefaultLanguage = "ar")
    {
        var expiresAt = DateTime.UtcNow.AddMinutes(_options.AccessTokenMinutes);
        var claims = new List<Claim>
        {
            new(JwtClaimNames.UserId, user.Id.ToString()),
            new(JwtClaimNames.Email, user.Email),
            new(JwtClaimNames.OrganizationId, organizationId.ToString()),
            new(JwtClaimNames.OrganizationLanguage, organizationDefaultLanguage is "ar" or "en" ? organizationDefaultLanguage : "ar"),
        };
        if (!string.IsNullOrWhiteSpace(user.PreferredLanguage))
        {
            claims.Add(new Claim(JwtClaimNames.UserLanguage, user.PreferredLanguage));
        }

        foreach (var role in roles)
        {
            claims.Add(new Claim(JwtClaimNames.Role, role));
        }

        foreach (var permission in permissions)
        {
            claims.Add(new Claim(JwtClaimNames.Permission, permission));
        }

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            expires: expiresAt,
            signingCredentials: _signingCredentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}
