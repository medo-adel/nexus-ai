using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Organizations.DTOs;
using Nexus.Domain.Authorization;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Organizations.Commands;

/// <summary>PUT /api/v1/organizations/{organizationId} (§5.3) — full replacement
/// of name + defaultLanguage only.</summary>
public sealed record UpdateOrganizationCommand(Guid OrganizationId, string Name, string DefaultLanguage)
    : IRequest<Result<OrganizationDto>>;

public sealed class UpdateOrganizationCommandValidator : AbstractValidator<UpdateOrganizationCommand>
{
    public UpdateOrganizationCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.DefaultLanguage).Must(v => v is "ar" or "en")
            .WithMessage("DefaultLanguage must be 'ar' or 'en'.");
    }
}

public sealed class UpdateOrganizationCommandHandler : IRequestHandler<UpdateOrganizationCommand, Result<OrganizationDto>>
{
    private readonly IRepository<Organization> _organizations;
    private readonly IAuditLogWriter _audit;
    private readonly ICurrentTenant _tenant;

    public UpdateOrganizationCommandHandler(
        IRepository<Organization> organizations, IAuditLogWriter audit, ICurrentTenant tenant)
    {
        _organizations = organizations;
        _audit = audit;
        _tenant = tenant;
    }

    public async Task<Result<OrganizationDto>> Handle(UpdateOrganizationCommand request, CancellationToken ct)
    {
        // The query filter returns null for another org's row: cross-tenant
        // reads look exactly like "not found" (§3.6).
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<OrganizationDto>.NotFound("Organization not found.");
        }

        organization.Name = request.Name.Trim();
        organization.DefaultLanguage = request.DefaultLanguage;
        organization.UpdatedAt = DateTime.UtcNow;
        organization.UpdatedBy = _tenant.UserId;
        if (organization.Slug != SlugHelper.FromName(request.Name))
        {
            organization.Slug = await UniqueSlugAsync(SlugHelper.FromName(request.Name), organization.Id, ct);
        }

        _organizations.Update(organization);
        await _organizations.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "organization.updated", organization.Id, _tenant.UserId,
            entityType: "Organization", entityId: organization.Id,
            detailsJson: JsonSerializer.Serialize(new { name = organization.Name, defaultLanguage = organization.DefaultLanguage }),
            cancellationToken: ct);
        return Result<OrganizationDto>.Success(OrganizationMapper.ToDto(organization));
    }

    private async Task<string> UniqueSlugAsync(string baseSlug, Guid selfId, CancellationToken ct)
    {
        var slug = baseSlug;
        var attempt = 1;
        while (await _organizations.AnyUnfilteredAsync(o => o.Slug == slug && o.Id != selfId, ct))
        {
            attempt++;
            slug = $"{baseSlug}-{attempt}";
        }

        return slug;
    }
}

/// <summary>
/// PATCH /api/v1/organizations/{organizationId}/settings (§5.4).
/// Only present fields change. NOTE: `defaultAgentModel` is accepted but NOT
/// persisted in Phase 3 — agent configuration is a Phase 4 deliverable and no
/// agent-config storage exists yet. `approvalExpiryHours` is not accepted in
/// v1 (locked at 24).
/// </summary>
public sealed record UpdateOrganizationSettingsCommand(
    Guid OrganizationId,
    string? DefaultLanguage,
    string? DefaultAgentModel)
    : IRequest<Result<OrganizationDto>>;

public sealed class UpdateOrganizationSettingsCommandValidator : AbstractValidator<UpdateOrganizationSettingsCommand>
{
    public UpdateOrganizationSettingsCommandValidator()
    {
        RuleFor(x => x.DefaultLanguage).Must(v => v is null or "ar" or "en")
            .WithMessage("DefaultLanguage must be 'ar' or 'en'.");
    }
}

public sealed class UpdateOrganizationSettingsCommandHandler : IRequestHandler<UpdateOrganizationSettingsCommand, Result<OrganizationDto>>
{
    private readonly IRepository<Organization> _organizations;
    private readonly IAuditLogWriter _audit;
    private readonly ICurrentTenant _tenant;

    public UpdateOrganizationSettingsCommandHandler(
        IRepository<Organization> organizations, IAuditLogWriter audit, ICurrentTenant tenant)
    {
        _organizations = organizations;
        _audit = audit;
        _tenant = tenant;
    }

    public async Task<Result<OrganizationDto>> Handle(UpdateOrganizationSettingsCommand request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<OrganizationDto>.NotFound("Organization not found.");
        }

        if (request.DefaultLanguage is not null)
        {
            organization.DefaultLanguage = request.DefaultLanguage;
        }

        organization.UpdatedAt = DateTime.UtcNow;
        organization.UpdatedBy = _tenant.UserId;
        _organizations.Update(organization);
        await _organizations.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "organization.updated", organization.Id, _tenant.UserId,
            entityType: "Organization", entityId: organization.Id,
            detailsJson: JsonSerializer.Serialize(new { settings = "updated" }),
            cancellationToken: ct);
        return Result<OrganizationDto>.Success(OrganizationMapper.ToDto(organization));
    }
}

/// <summary>
/// DELETE /api/v1/organizations/{organizationId} (§5.5).
/// DEVIATION from §5.5 (recorded in docs/handover/phase3.md): the contract
/// calls this destructive and irreversible, but docs/database/02-entities.md
/// §4 requires soft-deleted orgs to be retained 90 days then hard-deleted by
/// an audited purge. Phase 3 implements the soft delete (IsDeleted +
/// PendingDeletion + memberships/roles removed); the purge job is Phase 8.
/// </summary>
public sealed record DeleteOrganizationCommand(Guid OrganizationId) : IRequest<Result>;

public sealed class DeleteOrganizationCommandHandler : IRequestHandler<DeleteOrganizationCommand, Result>
{
    private readonly IRepository<Organization> _organizations;
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IRepository<Role> _roles;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IAuditLogWriter _audit;
    private readonly ICurrentTenant _tenant;

    public DeleteOrganizationCommandHandler(
        IRepository<Organization> organizations,
        IRepository<OrganizationMembership> memberships,
        IRepository<Role> roles,
        IRepository<UserRole> userRoles,
        IAuditLogWriter audit,
        ICurrentTenant tenant)
    {
        _organizations = organizations;
        _memberships = memberships;
        _roles = roles;
        _userRoles = userRoles;
        _audit = audit;
        _tenant = tenant;
    }

    public async Task<Result> Handle(DeleteOrganizationCommand request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result.NotFound("Organization not found.");
        }

        organization.IsDeleted = true;
        organization.DeletedAt = DateTime.UtcNow;
        organization.Status = "PendingDeletion";
        organization.UpdatedAt = DateTime.UtcNow;
        organization.UpdatedBy = _tenant.UserId;
        _organizations.Update(organization);

        // Memberships/roles of a deleted org must stop granting access at once.
        var memberships = await _memberships.ListAsync(m => m.OrganizationId == organization.Id, 1, 500, cancellationToken: ct);
        foreach (var membership in memberships.Items)
        {
            membership.Status = "Removed";
            membership.IsDeleted = true;
            membership.DeletedAt = DateTime.UtcNow;
            _memberships.Update(membership);
        }

        var roles = await _roles.ListAsync(r => r.OrganizationId == organization.Id, 1, 500, cancellationToken: ct);
        foreach (var role in roles.Items)
        {
            role.IsDeleted = true;
            role.DeletedAt = DateTime.UtcNow;
            _roles.Update(role);
        }

        var userRoles = await _userRoles.ListAsync(ur => ur.OrganizationId == organization.Id, 1, 500, cancellationToken: ct);
        foreach (var userRole in userRoles.Items)
        {
            userRole.IsDeleted = true;
            _userRoles.Update(userRole);
        }

        await _organizations.SaveChangesAsync(ct);

        await _audit.WriteAsync(
            "organization.updated", organization.Id, _tenant.UserId,
            entityType: "Organization", entityId: organization.Id,
            detailsJson: JsonSerializer.Serialize(new { action = "deleted", mode = "soft-delete" }),
            cancellationToken: ct);
        return Result.Success();
    }
}
