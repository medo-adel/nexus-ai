using FluentValidation;
using MediatR;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Domain.Identity;

namespace Nexus.Application.Identity.Commands;

/// <summary>POST /api/v1/auth/change-password (§4.5). Also revokes every refresh
/// token (docs/database/02-entities.md §4: tokens are deleted on password change).</summary>
public sealed record ChangePasswordCommand(Guid UserId, string CurrentPassword, string NewPassword)
    : IRequest<Result>;

public sealed class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword)
            .NotEmpty()
            .Must(PasswordPolicy.IsValid)
            .WithMessage(PasswordPolicy.Description);
        RuleFor(x => x).Must(x => x.CurrentPassword != x.NewPassword)
            .WithMessage("The new password must be different from the current password.");
    }
}

public sealed class ChangePasswordCommandHandler : IRequestHandler<ChangePasswordCommand, Result>
{
    private readonly IRepository<User> _users;
    private readonly IPasswordHasherService _passwords;
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IAuditLogWriter _audit;
    private readonly ICurrentTenant _tenant;

    public ChangePasswordCommandHandler(
        IRepository<User> users,
        IPasswordHasherService passwords,
        IRefreshTokenService refreshTokens,
        IAuditLogWriter audit,
        ICurrentTenant tenant)
    {
        _users = users;
        _passwords = passwords;
        _refreshTokens = refreshTokens;
        _audit = audit;
        _tenant = tenant;
    }

    public async Task<Result> Handle(ChangePasswordCommand request, CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(request.UserId, ct);
        if (user is null)
        {
            return Result.NotFound("User not found.");
        }

        if (!_passwords.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword))
        {
            return Result.Unauthorized("The current password is incorrect.");
        }

        user.PasswordHash = _passwords.HashPassword(user, request.NewPassword);
        user.UpdatedAt = DateTime.UtcNow;
        _users.Update(user);
        await _users.SaveChangesAsync(ct);

        await _refreshTokens.RevokeAllForUserAsync(user.Id, "PasswordChanged", ct);

        await _audit.WriteAsync(
            "user.updated", _tenant.OrganizationId, user.Id,
            entityType: "User", entityId: user.Id,
            detailsJson: "{\"field\":\"password\"}", cancellationToken: ct);
        return Result.Success();
    }
}

/// <summary>
/// POST /api/v1/auth/forgot-password (§4.6). Always 202 with the same message,
/// even for an unknown email. Email delivery is out of scope in Phase 3: the
/// reset token is stored (hashed, 1h expiry) and NOT emailed — the operator
/// flow for delivering it is an open item, not a silent fake send.
/// </summary>
public sealed record ForgotPasswordCommand(string Email) : IRequest<Result<string>>;

public sealed class ForgotPasswordCommandValidator : AbstractValidator<ForgotPasswordCommand>
{
    public ForgotPasswordCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(320);
    }
}

public sealed class ForgotPasswordCommandHandler : IRequestHandler<ForgotPasswordCommand, Result<string>>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<PasswordResetToken> _resetTokens;

    public ForgotPasswordCommandHandler(IRepository<User> users, IRepository<PasswordResetToken> resetTokens)
    {
        _users = users;
        _resetTokens = resetTokens;
    }

    public async Task<Result<string>> Handle(ForgotPasswordCommand request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await _users.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (user is not null && user.IsActive)
        {
            var plainToken = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
                .Replace("+", "-").Replace("/", "_").TrimEnd('=');
            var token = new PasswordResetToken
            {
                UserId = user.Id,
                TokenHash = HashHelper.Sha256Hex(plainToken),
                ExpiresAt = DateTime.UtcNow.AddHours(1),
            };
            await _resetTokens.AddAsync(token, ct);
            await _resetTokens.SaveChangesAsync(ct);
            // NOTE: no email is sent in Phase 3 (no email provider chosen — see
            // docs/README.md open question 7). The token exists only as a hash
            // in the database; delivery must be added with the provider.
        }

        return Result<string>.Success("If an account exists, a reset link has been sent.");
    }
}

/// <summary>POST /api/v1/auth/reset-password (§4.7). Consumes the reset token
/// (single use) and revokes every refresh token.</summary>
public sealed record ResetPasswordCommand(string Token, string NewPassword) : IRequest<Result>;

public sealed class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.Token).NotEmpty();
        RuleFor(x => x.NewPassword)
            .NotEmpty()
            .Must(PasswordPolicy.IsValid)
            .WithMessage(PasswordPolicy.Description);
    }
}

public sealed class ResetPasswordCommandHandler : IRequestHandler<ResetPasswordCommand, Result>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<PasswordResetToken> _resetTokens;
    private readonly IPasswordHasherService _passwords;
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IAuditLogWriter _audit;
    private readonly ICurrentTenant _tenant;

    public ResetPasswordCommandHandler(
        IRepository<User> users,
        IRepository<PasswordResetToken> resetTokens,
        IPasswordHasherService passwords,
        IRefreshTokenService refreshTokens,
        IAuditLogWriter audit,
        ICurrentTenant tenant)
    {
        _users = users;
        _resetTokens = resetTokens;
        _passwords = passwords;
        _refreshTokens = refreshTokens;
        _audit = audit;
        _tenant = tenant;
    }

    public async Task<Result> Handle(ResetPasswordCommand request, CancellationToken ct)
    {
        var hash = HashHelper.Sha256Hex(request.Token);
        var token = await _resetTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token is null || !token.IsActive)
        {
            return Result.Unauthorized("The reset token is invalid or expired.");
        }

        var user = await _users.GetByIdAsync(token.UserId, ct);
        if (user is null || !user.IsActive)
        {
            return Result.Unauthorized("The reset token is invalid or expired.");
        }

        token.UsedAt = DateTime.UtcNow;
        _resetTokens.Update(token);

        user.PasswordHash = _passwords.HashPassword(user, request.NewPassword);
        user.UpdatedAt = DateTime.UtcNow;
        _users.Update(user);

        await _users.SaveChangesAsync(ct);
        await _refreshTokens.RevokeAllForUserAsync(user.Id, "PasswordChanged", ct);

        await _audit.WriteAsync(
            "user.updated", _tenant.OrganizationId, user.Id,
            entityType: "User", entityId: user.Id,
            detailsJson: "{\"field\":\"password\",\"via\":\"reset\"}", cancellationToken: ct);
        return Result.Success();
    }
}
