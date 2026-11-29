using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Identity.DTOs;
using Nexus.Domain.Authorization;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Organizations.Users.Commands;

/// <summary>
/// PATCH /api/v1/organizations/{organizationId}/users/{userId} (§5.9).
/// Admin/Owner (users.update) may change anything; a user may change only
/// their own fullName / language. Role changes go through the shared rules
/// (never the last Owner, never the Owner's role, no ownership transfer).
/// </summary>
public sealed record UpdateUserCommand(
    Guid OrganizationId,
    Guid UserId,
    Guid ActorUserId,
    string? FullName,
    string? Language,
    string? Role)
    : IRequest<Result<UserDto>>;

public sealed class UpdateUserCommandValidator : AbstractValidator<UpdateUserCommand>
{
    public UpdateUserCommandValidator()
    {
        RuleFor(x => x.FullName).MaximumLength(200).When(x => x.FullName is not null);
        RuleFor(x => x.Language).Must(v => v is null or "ar" or "en")
            .WithMessage("Language must be 'ar' or 'en'.");
        RuleFor(x => x.Role).Must(v => v is null || RoleNames.All.Contains(v))
            .WithMessage("Role must be Owner, Admin, Member or Viewer.");
    }
}

public sealed class UpdateUserCommandHandler : IRequestHandler<UpdateUserCommand, Result<UserDto>>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<Organization> _organizations;
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IRepository<Role> _roles;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IAuditLogWriter _audit;
    private readonly ICurrentTenant _tenant;

    public UpdateUserCommandHandler(
        IRepository<User> users,
        IRepository<Organization> organizations,
        IRepository<OrganizationMembership> memberships,
        IRepository<Role> roles,
        IRepository<UserRole> userRoles,
        IAuditLogWriter audit,
        ICurrentTenant tenant)
    {
        _users = users;
        _organizations = organizations;
        _memberships = memberships;
        _roles = roles;
        _userRoles = userRoles;
        _audit = audit;
        _tenant = tenant;
    }

    public async Task<Result<UserDto>> Handle(UpdateUserCommand request, CancellationToken ct)
    {
        var isSelf = request.ActorUserId == request.UserId;
        var canManageUsers = _tenant.HasPermission(PermissionCatalog.UsersUpdate);

        if (!isSelf && !canManageUsers)
        {
            return Result<UserDto>.Forbidden("You do not have permission to update other users.");
        }

        if (isSelf && !canManageUsers && request.Role is not null)
        {
            return Result<UserDto>.Forbidden("You cannot change your own role.");
        }

        var membership = await _memberships.FirstOrDefaultAsync(
            m => m.OrganizationId == request.OrganizationId && m.UserId == request.UserId, ct);
        if (membership is null)
        {
            return Result<UserDto>.NotFound("User not found in this organization.");
        }

        var user = await _users.GetByIdAsync(request.UserId, ct);
        if (user is null)
        {
            return Result<UserDto>.NotFound("User not found.");
        }

        if (request.FullName is not null)
        {
            user.FullName = request.FullName.Trim();
        }

        if (request.Language is not null)
        {
            user.PreferredLanguage = request.Language;
        }

        user.UpdatedAt = DateTime.UtcNow;
        _users.Update(user);

        string roleName = "Member";
        if (request.Role is not null)
        {
            var roleError = await RoleAssignmentHelper.ReplaceRoleAsync(
                _userRoles, _roles, request.OrganizationId, request.UserId, request.Role, request.ActorUserId, ct);
            if (roleError is not null)
            {
                return Result<UserDto>.Conflict(roleError);
            }

            roleName = request.Role;
            await _audit.WriteAsync(
                "role.assigned", request.OrganizationId, request.ActorUserId,
                entityType: "User", entityId: user.Id,
                detailsJson: JsonSerializer.Serialize(new { role = request.Role }),
                cancellationToken: ct);
        }
        else
        {
            var assignments = await _userRoles.ListAsync(
                ur => ur.OrganizationId == request.OrganizationId && ur.UserId == user.Id,
                1, 100, cancellationToken: ct);
            var roleIds = assignments.Items.Select(ur => ur.RoleId).ToHashSet();
            var roles = await _roles.ListAsync(
                r => roleIds.Contains(r.Id), 1, 100, cancellationToken: ct);
            roleName = roles.Items.Count > 0 ? roles.Items[0].Name : "Member";
        }

        await _users.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "user.updated", request.OrganizationId, request.ActorUserId,
            entityType: "User", entityId: user.Id,
            detailsJson: JsonSerializer.Serialize(new { fullName = user.FullName, language = user.PreferredLanguage }),
            cancellationToken: ct);

        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        var language = user.PreferredLanguage ?? organization?.DefaultLanguage ?? "ar";
        return Result<UserDto>.Success(new UserDto(
            user.Id, user.Email, user.FullName, request.OrganizationId, roleName, language, user.CreatedAt));
    }
}

/// <summary>DELETE /api/v1/organizations/{organizationId}/users/{userId} (§5.10).
/// Removes the membership (and role assignments); the user row is retained
/// per the retention rule (anonymisation, not hard delete, while history exists).
/// Deleting the last Owner — including deleting yourself as sole Owner — is a 409.</summary>
public sealed record DeleteUserCommand(Guid OrganizationId, Guid UserId, Guid ActorUserId)
    : IRequest<Result>;

public sealed class DeleteUserCommandHandler : IRequestHandler<DeleteUserCommand, Result>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IRepository<Role> _roles;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IAuditLogWriter _audit;

    public DeleteUserCommandHandler(
        IRepository<User> users,
        IRepository<OrganizationMembership> memberships,
        IRepository<Role> roles,
        IRepository<UserRole> userRoles,
        IAuditLogWriter audit)
    {
        _users = users;
        _memberships = memberships;
        _roles = roles;
        _userRoles = userRoles;
        _audit = audit;
    }

    public async Task<Result> Handle(DeleteUserCommand request, CancellationToken ct)
    {
        var membership = await _memberships.FirstOrDefaultAsync(
            m => m.OrganizationId == request.OrganizationId && m.UserId == request.UserId, ct);
        if (membership is null)
        {
            return Result.NotFound("User not found in this organization.");
        }

        if (await RoleAssignmentHelper.IsLastOwnerAsync(
                _userRoles, _roles, request.OrganizationId, request.UserId, ct))
        {
            return Result.Conflict("The last Owner of the organization cannot be removed.");
        }

        membership.Status = "Removed";
        membership.IsDeleted = true;
        membership.DeletedAt = DateTime.UtcNow;
        _memberships.Update(membership);

        var assignments = await _userRoles.ListAsync(
            ur => ur.OrganizationId == request.OrganizationId && ur.UserId == request.UserId,
            1, 100, cancellationToken: ct);
        foreach (var assignment in assignments.Items)
        {
            assignment.IsDeleted = true;
            _userRoles.Update(assignment);
        }

        await _memberships.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "user.deleted", request.OrganizationId, request.ActorUserId,
            entityType: "User", entityId: request.UserId,
            detailsJson: JsonSerializer.Serialize(new { action = "membership-removed" }),
            cancellationToken: ct);
        return Result.Success();
    }
}

/// <summary>POST /api/v1/organizations/{organizationId}/users/{userId}/roles (§5.11).
/// Explicit role-assignment endpoint (same effect as PATCH with role, audited as a role assignment).</summary>
public sealed record AssignRoleCommand(Guid OrganizationId, Guid UserId, Guid ActorUserId, string Role)
    : IRequest<Result<UserDto>>;

public sealed class AssignRoleCommandValidator : AbstractValidator<AssignRoleCommand>
{
    public AssignRoleCommandValidator()
    {
        RuleFor(x => x.Role).Must(r => RoleNames.All.Contains(r))
            .WithMessage("Role must be Owner, Admin, Member or Viewer.");
    }
}

public sealed class AssignRoleCommandHandler : IRequestHandler<AssignRoleCommand, Result<UserDto>>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<Organization> _organizations;
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IRepository<Role> _roles;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IAuditLogWriter _audit;

    public AssignRoleCommandHandler(
        IRepository<User> users,
        IRepository<Organization> organizations,
        IRepository<OrganizationMembership> memberships,
        IRepository<Role> roles,
        IRepository<UserRole> userRoles,
        IAuditLogWriter audit)
    {
        _users = users;
        _organizations = organizations;
        _memberships = memberships;
        _roles = roles;
        _userRoles = userRoles;
        _audit = audit;
    }

    public async Task<Result<UserDto>> Handle(AssignRoleCommand request, CancellationToken ct)
    {
        var membership = await _memberships.FirstOrDefaultAsync(
            m => m.OrganizationId == request.OrganizationId && m.UserId == request.UserId, ct);
        if (membership is null)
        {
            return Result<UserDto>.NotFound("User not found in this organization.");
        }

        var roleError = await RoleAssignmentHelper.ReplaceRoleAsync(
            _userRoles, _roles, request.OrganizationId, request.UserId, request.Role, request.ActorUserId, ct);
        if (roleError is not null)
        {
            return Result<UserDto>.Conflict(roleError);
        }

        await _userRoles.SaveChangesAsync(ct);

        var user = await _users.GetByIdAsync(request.UserId, ct);
        if (user is null)
        {
            return Result<UserDto>.NotFound("User not found.");
        }

        await _audit.WriteAsync(
            "role.assigned", request.OrganizationId, request.ActorUserId,
            entityType: "User", entityId: user.Id,
            detailsJson: JsonSerializer.Serialize(new { role = request.Role }),
            cancellationToken: ct);

        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        var language = user.PreferredLanguage ?? organization?.DefaultLanguage ?? "ar";
        return Result<UserDto>.Success(new UserDto(
            user.Id, user.Email, user.FullName, request.OrganizationId, request.Role, language, user.CreatedAt));
    }
}
