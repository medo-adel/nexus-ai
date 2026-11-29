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

/// <summary>POST /api/v1/auth/refresh (§4.2). Rotates the refresh token: the old
/// one is invalidated and a new pair is issued. Reuse of an already-rotated
/// token revokes the whole family and returns 401 refresh_token_invalid.</summary>
public sealed record RefreshTokenCommand(string RefreshToken, string? IpAddress = null)
    : IRequest<Result<AuthResponseDto>>;

public sealed class RefreshTokenCommandValidator : AbstractValidator<RefreshTokenCommand>
{
    public RefreshTokenCommandValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty();
    }
}

public sealed class RefreshTokenCommandHandler : IRequestHandler<RefreshTokenCommand, Result<AuthResponseDto>>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<Organization> _organizations;
    private readonly IOrgAccessService _access;
    private readonly IJwtTokenService _jwt;
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IAuditLogWriter _audit;

    public RefreshTokenCommandHandler(
        IRepository<User> users,
        IRepository<Organization> organizations,
        IOrgAccessService access,
        IJwtTokenService jwt,
        IRefreshTokenService refreshTokens,
        IAuditLogWriter audit)
    {
        _users = users;
        _organizations = organizations;
        _access = access;
        _jwt = jwt;
        _refreshTokens = refreshTokens;
        _audit = audit;
    }

    public async Task<Result<AuthResponseDto>> Handle(RefreshTokenCommand request, CancellationToken ct)
    {
        var rotated = await _refreshTokens.RotateAsync(request.RefreshToken, request.IpAddress, ct);
        if (rotated is null)
        {
            return Result<AuthResponseDto>.Failure("refresh_token_invalid", "The refresh token is invalid, expired, or already used.");
        }

        var user = await _users.GetByIdAsync(rotated.Token.UserId, ct);
        if (user is null || !user.IsActive)
        {
            return Result<AuthResponseDto>.Failure("refresh_token_invalid", "The refresh token is invalid, expired, or already used.");
        }

        var organizationId = await _access.GetDefaultOrganizationIdAsync(user.Id, ct);
        if (organizationId is null)
        {
            return Result<AuthResponseDto>.Failure("refresh_token_invalid", "The refresh token is invalid, expired, or already used.");
        }

        var organization = await _organizations.GetByIdUnfilteredAsync(organizationId.Value, ct);
        if (organization is null)
        {
            return Result<AuthResponseDto>.Failure("refresh_token_invalid", "The refresh token is invalid, expired, or already used.");
        }

        var roles = await _access.GetRoleNamesAsync(user.Id, organizationId.Value, ct);
        var permissions = await _access.GetPermissionsAsync(user.Id, organizationId.Value, ct);
        var language = user.PreferredLanguage ?? organization.DefaultLanguage ?? "ar";

        var (accessToken, accessExpiresAt) = _jwt.CreateAccessToken(user, organizationId.Value, roles, permissions, language);

        await _audit.WriteAsync(
            "auth.login", organizationId.Value, user.Id,
            entityType: "User", entityId: user.Id,
            detailsJson: JsonSerializer.Serialize(new { via = "refresh" }),
            ipAddress: request.IpAddress, cancellationToken: ct);

        var userDto = new UserDto(user.Id, user.Email, user.FullName, organizationId.Value,
            roles.Count > 0 ? roles[0] : "Member", language, user.CreatedAt);
        return Result<AuthResponseDto>.Success(new AuthResponseDto(
            accessToken, accessExpiresAt, rotated.PlainToken, rotated.Token.ExpiresAt, userDto));
    }
}

/// <summary>POST /api/v1/auth/logout (§4.3). Revokes the presented refresh token only.</summary>
public sealed record LogoutCommand(Guid UserId, string RefreshToken, string? IpAddress = null)
    : IRequest<Result>;

public sealed class LogoutCommandValidator : AbstractValidator<LogoutCommand>
{
    public LogoutCommandValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty();
    }
}

public sealed class LogoutCommandHandler : IRequestHandler<LogoutCommand, Result>
{
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IAuditLogWriter _audit;
    private readonly ICurrentTenant _tenant;

    public LogoutCommandHandler(IRefreshTokenService refreshTokens, IAuditLogWriter audit, ICurrentTenant tenant)
    {
        _refreshTokens = refreshTokens;
        _audit = audit;
        _tenant = tenant;
    }

    public async Task<Result> Handle(LogoutCommand request, CancellationToken ct)
    {
        // Logout is idempotent: an unknown token still succeeds.
        await _refreshTokens.RevokeAsync(request.RefreshToken, "Logout", ct);
        await _audit.WriteAsync(
            "auth.logout", _tenant.OrganizationId, request.UserId,
            entityType: "User", entityId: request.UserId,
            ipAddress: request.IpAddress, cancellationToken: ct);
        return Result.Success();
    }
}

/// <summary>POST /api/v1/auth/logout-all (§4.4). Revokes every refresh token of the user.</summary>
public sealed record LogoutAllCommand(Guid UserId, string? IpAddress = null) : IRequest<Result>;

public sealed class LogoutAllCommandHandler : IRequestHandler<LogoutAllCommand, Result>
{
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IAuditLogWriter _audit;
    private readonly ICurrentTenant _tenant;

    public LogoutAllCommandHandler(IRefreshTokenService refreshTokens, IAuditLogWriter audit, ICurrentTenant tenant)
    {
        _refreshTokens = refreshTokens;
        _audit = audit;
        _tenant = tenant;
    }

    public async Task<Result> Handle(LogoutAllCommand request, CancellationToken ct)
    {
        await _refreshTokens.RevokeAllForUserAsync(request.UserId, "LogoutAll", ct);
        await _audit.WriteAsync(
            "auth.logout", _tenant.OrganizationId, request.UserId,
            entityType: "User", entityId: request.UserId,
            detailsJson: JsonSerializer.Serialize(new { scope = "all" }),
            ipAddress: request.IpAddress, cancellationToken: ct);
        return Result.Success();
    }
}
