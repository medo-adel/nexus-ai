using System.Security.Cryptography;
using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Organizations.Users.DTOs;
using Nexus.Domain.Authorization;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Organizations.Users.Commands;

/// <summary>
/// POST /api/v1/organizations/{organizationId}/users/invite (§5.7).
/// Creates an Invited membership (+ a user row with an unusable random
/// password when the email is new). Invitations expire after 7 days
/// (Phase 3 decision). Email delivery / accept flow is out of scope in v1.
/// Idempotency-Key: yes.
/// </summary>
public sealed record InviteUserCommand(
    Guid OrganizationId,
    string Email,
    string FullName,
    string Role,
    string? Language,
    Guid InvitedBy,
    string? IdempotencyKey = null,
    string? IpAddress = null)
    : IRequest<Result<InvitationDto>>;

public sealed class InviteUserCommandValidator : AbstractValidator<InviteUserCommand>
{
    public InviteUserCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(320);
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Role).Must(r => RoleNames.All.Contains(r))
            .WithMessage("Role must be Owner, Admin, Member or Viewer.");
        RuleFor(x => x.Language).Must(v => v is null or "ar" or "en")
            .WithMessage("Language must be 'ar' or 'en'.");
    }
}

public sealed class InviteUserCommandHandler : IRequestHandler<InviteUserCommand, Result<InvitationDto>>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IRepository<Role> _roles;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IPasswordHasherService _passwords;
    private readonly IAuditLogWriter _audit;
    private readonly IIdempotencyStore _idempotency;

    public InviteUserCommandHandler(
        IRepository<User> users,
        IRepository<OrganizationMembership> memberships,
        IRepository<Role> roles,
        IRepository<UserRole> userRoles,
        IPasswordHasherService passwords,
        IAuditLogWriter audit,
        IIdempotencyStore idempotency)
    {
        _users = users;
        _memberships = memberships;
        _roles = roles;
        _userRoles = userRoles;
        _passwords = passwords;
        _audit = audit;
        _idempotency = idempotency;
    }

    public async Task<Result<InvitationDto>> Handle(InviteUserCommand request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"invite:{request.OrganizationId}:{request.IdempotencyKey}";
        var bodyHash = HashHelper.Sha256Hex($"{request.OrganizationId}|{email}|{request.Role}");
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.BodyHash != bodyHash)
                {
                    return Result<InvitationDto>.Failure(
                        "idempotency_conflict", "The same Idempotency-Key was used with a different request body.");
                }

                var replay = await _memberships.GetByIdAsync(existing.ResourceId, ct);
                if (replay is not null)
                {
                    return Result<InvitationDto>.Success(ToDto(replay, email, request.Role));
                }
            }
        }

        if (request.Role == RoleNames.Owner)
        {
            return Result<InvitationDto>.Conflict("Ownership cannot be granted by invitation in v1.");
        }

        var role = await _roles.FirstOrDefaultAsync(
            r => r.OrganizationId == request.OrganizationId && r.Name == request.Role, ct);
        if (role is null)
        {
            return Result<InvitationDto>.NotFound($"Role '{request.Role}' does not exist in this organization.");
        }

        var user = await _users.FirstOrDefaultAsync(u => u.Email == email, ct);
        OrganizationMembership? membership = null;
        if (user is not null)
        {
            membership = await _memberships.FirstOrDefaultAsync(
                m => m.OrganizationId == request.OrganizationId && m.UserId == user.Id, ct);
        }

        if (membership is not null)
        {
            if (membership.Status == "Active")
            {
                return Result<InvitationDto>.Conflict("This user is already a member of the organization.");
            }

            if (membership.Status == "Invited")
            {
                return Result<InvitationDto>.Conflict("A pending invitation already exists for this user.");
            }

            return Result<InvitationDto>.Conflict("This user was removed from the organization.");
        }

        var isNewUser = user is null;
        if (isNewUser)
        {
            // Unusable random password: the invitee sets a real password via
            // the password-reset flow once the accept flow exists (Phase 7).
            var randomPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            user = new User
            {
                Email = email,
                FullName = request.FullName.Trim(),
                PreferredLanguage = request.Language,
                IsActive = true,
                EmailConfirmed = false,
            };
            user.PasswordHash = _passwords.HashPassword(user, randomPassword);
            await _users.AddAsync(user, ct);
        }

        membership = new OrganizationMembership
        {
            OrganizationId = request.OrganizationId,
            UserId = user!.Id,
            Status = "Invited",
            InvitedBy = request.InvitedBy,
            CreatedBy = request.InvitedBy,
        };
        await _memberships.AddAsync(membership, ct);

        await _userRoles.AddAsync(new UserRole
        {
            OrganizationId = request.OrganizationId,
            UserId = user.Id,
            RoleId = role.Id,
            AssignedBy = request.InvitedBy,
        }, ct);

        await _memberships.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(bodyHash, membership.Id), ct);
        }

        if (isNewUser)
        {
            await _audit.WriteAsync(
                "user.created", request.OrganizationId, request.InvitedBy,
                entityType: "User", entityId: user.Id,
                detailsJson: JsonSerializer.Serialize(new { via = "invite", role = request.Role }),
                ipAddress: request.IpAddress, cancellationToken: ct);
        }

        await _audit.WriteAsync(
            "role.assigned", request.OrganizationId, request.InvitedBy,
            entityType: "User", entityId: user.Id,
            detailsJson: JsonSerializer.Serialize(new { role = request.Role, via = "invite" }),
            ipAddress: request.IpAddress, cancellationToken: ct);

        return Result<InvitationDto>.Success(ToDto(membership, email, request.Role));
    }

    private static InvitationDto ToDto(OrganizationMembership membership, string email, string role) => new(
        membership.Id,
        email,
        role,
        Status: "pending",
        ExpiresAt: membership.CreatedAt.AddDays(7),
        CreatedAt: membership.CreatedAt);
}
