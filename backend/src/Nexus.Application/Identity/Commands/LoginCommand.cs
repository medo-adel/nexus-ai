using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Common.Services;
using Nexus.Application.Identity.DTOs;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Identity.Commands;

/// <summary>POST /api/v1/auth/login (§4.1). OrganizationId is optional: when a
/// user belongs to several orgs they may pick one; otherwise the most recently
/// joined active membership is used. Wrong email/password returns the same
/// 401 either way (no user enumeration).</summary>
public sealed record LoginCommand(string Email, string Password, Guid? OrganizationId = null, string? IpAddress = null)
    : IRequest<Result<AuthResponseDto>>;

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(320);
        RuleFor(x => x.Password).NotEmpty();
    }
}

public sealed class LoginCommandHandler : IRequestHandler<LoginCommand, Result<AuthResponseDto>>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<Organization> _organizations;
    private readonly IOrgAccessService _access;
    private readonly IJwtTokenService _jwt;
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IPasswordHasherService _passwords;
    private readonly IAuditLogWriter _audit;

    public LoginCommandHandler(
        IRepository<User> users,
        IRepository<Organization> organizations,
        IOrgAccessService access,
        IJwtTokenService jwt,
        IRefreshTokenService refreshTokens,
        IPasswordHasherService passwords,
        IAuditLogWriter audit)
    {
        _users = users;
        _organizations = organizations;
        _access = access;
        _jwt = jwt;
        _refreshTokens = refreshTokens;
        _passwords = passwords;
        _audit = audit;
    }

    public async Task<Result<AuthResponseDto>> Handle(LoginCommand request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await _users.FirstOrDefaultAsync(u => u.Email == email, ct);

        // Same failure for unknown email, disabled account, or wrong password.
        if (user is null || !user.IsActive || !_passwords.VerifyHashedPassword(user, user.PasswordHash, request.Password))
        {
            return Result<AuthResponseDto>.Unauthorized("Invalid email or password.");
        }

        Guid organizationId;
        if (request.OrganizationId.HasValue)
        {
            var membership = await _access.GetActiveMembershipAsync(user.Id, request.OrganizationId.Value, ct);
            if (membership is null)
            {
                return Result<AuthResponseDto>.Unauthorized("Invalid email or password.");
            }

            organizationId = request.OrganizationId.Value;
        }
        else
        {
            var defaultOrg = await _access.GetDefaultOrganizationIdAsync(user.Id, ct);
            if (defaultOrg is null)
            {
                return Result<AuthResponseDto>.Unauthorized("This account has no active organization.");
            }

            organizationId = defaultOrg.Value;
        }

        var organization = await _organizations.GetByIdUnfilteredAsync(organizationId, ct);
        if (organization is null)
        {
            return Result<AuthResponseDto>.Unauthorized("This account has no active organization.");
        }

        var roles = await _access.GetRoleNamesAsync(user.Id, organizationId, ct);
        var permissions = await _access.GetPermissionsAsync(user.Id, organizationId, ct);
        var language = user.PreferredLanguage ?? organization.DefaultLanguage ?? "ar";

        var (accessToken, accessExpiresAt) = _jwt.CreateAccessToken(user, organizationId, roles, permissions, language);
        var refresh = await _refreshTokens.CreateAsync(user.Id, request.IpAddress, TimeSpan.FromDays(30), ct);

        user.LastLoginAt = DateTime.UtcNow;
        _users.Update(user);
        await _users.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "auth.login", organizationId, user.Id,
            entityType: "User", entityId: user.Id,
            detailsJson: JsonSerializer.Serialize(new { via = "password" }),
            ipAddress: request.IpAddress, cancellationToken: ct);

        var userDto = new UserDto(user.Id, user.Email, user.FullName, organizationId,
            roles.Count > 0 ? roles[0] : "Member", language, user.CreatedAt);
        return Result<AuthResponseDto>.Success(new AuthResponseDto(
            accessToken, accessExpiresAt, refresh.PlainToken, refresh.Token.ExpiresAt, userDto));
    }
}
