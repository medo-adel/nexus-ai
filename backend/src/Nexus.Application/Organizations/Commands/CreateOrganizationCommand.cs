using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Identity.DTOs;
using Nexus.Application.Organizations.DTOs;
using Nexus.Domain.Authorization;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Organizations.Commands;

/// <summary>
/// POST /api/v1/organizations (§5.1): creates an organization AND its first
/// Owner user in one call. Seeds the four system roles + their permissions.
/// Idempotency-Key: yes (§3.8) — same key + same body replays the same org.
/// </summary>
public sealed record CreateOrganizationCommand(
    string Name,
    string? DefaultLanguage,
    string OwnerEmail,
    string OwnerFullName,
    string OwnerPassword,
    string? OwnerLanguage,
    string? IdempotencyKey = null,
    string? IpAddress = null)
    : IRequest<Result<CreateOrganizationResponse>>;

public sealed record CreateOrganizationResponse(
    OrganizationDto Organization,
    AuthResponseDto Auth);

public sealed class CreateOrganizationCommandValidator : AbstractValidator<CreateOrganizationCommand>
{
    public CreateOrganizationCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.DefaultLanguage).Must(v => v is null or "ar" or "en")
            .WithMessage("DefaultLanguage must be 'ar' or 'en'.");
        RuleFor(x => x.OwnerEmail).NotEmpty().EmailAddress().MaximumLength(320);
        RuleFor(x => x.OwnerFullName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.OwnerPassword)
            .NotEmpty()
            .Must(PasswordPolicy.IsValid)
            .WithMessage(PasswordPolicy.Description);
        RuleFor(x => x.OwnerLanguage).Must(v => v is null or "ar" or "en")
            .WithMessage("Language must be 'ar' or 'en'.");
    }
}

public sealed class CreateOrganizationCommandHandler : IRequestHandler<CreateOrganizationCommand, Result<CreateOrganizationResponse>>
{
    private readonly IRepository<User> _users;
    private readonly IRepository<Organization> _organizations;
    private readonly IRepository<OrganizationMembership> _memberships;
    private readonly IRepository<Role> _roles;
    private readonly IRepository<Permission> _permissions;
    private readonly IRepository<RolePermission> _rolePermissions;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IPasswordHasherService _passwords;
    private readonly IJwtTokenService _jwt;
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IAuditLogWriter _audit;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAgentSeeder _agentSeeder;

    public CreateOrganizationCommandHandler(
        IRepository<User> users,
        IRepository<Organization> organizations,
        IRepository<OrganizationMembership> memberships,
        IRepository<Role> roles,
        IRepository<Permission> permissions,
        IRepository<RolePermission> rolePermissions,
        IRepository<UserRole> userRoles,
        IPasswordHasherService passwords,
        IJwtTokenService jwt,
        IRefreshTokenService refreshTokens,
        IAuditLogWriter audit,
        IIdempotencyStore idempotency,
        IAgentSeeder agentSeeder)
    {
        _users = users;
        _organizations = organizations;
        _memberships = memberships;
        _roles = roles;
        _permissions = permissions;
        _rolePermissions = rolePermissions;
        _userRoles = userRoles;
        _passwords = passwords;
        _jwt = jwt;
        _refreshTokens = refreshTokens;
        _audit = audit;
        _idempotency = idempotency;
        _agentSeeder = agentSeeder;
    }

    public async Task<Result<CreateOrganizationResponse>> Handle(CreateOrganizationCommand request, CancellationToken ct)
    {
        var email = request.OwnerEmail.Trim().ToLowerInvariant();

        // Idempotency replay: same key + same body -> the same organization.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"org-create:{request.IdempotencyKey}";
        var bodyHash = HashHelper.Sha256Hex($"{request.Name}|{email}|{request.DefaultLanguage}|{request.OwnerFullName}");
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.BodyHash != bodyHash)
                {
                    return Result<CreateOrganizationResponse>.Failure(
                        "idempotency_conflict", "The same Idempotency-Key was used with a different request body.");
                }

                var replayOrg = await _organizations.GetByIdUnfilteredAsync(existing.ResourceId, ct);
                if (replayOrg is not null)
                {
                    return await BuildResponseAsync(replayOrg, email, request.IpAddress, ct);
                }
            }
        }

        var existingUser = await _users.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (existingUser is not null)
        {
            return Result<CreateOrganizationResponse>.Conflict("An account with this email already exists.");
        }

        var defaultLanguage = OrganizationMapper.ResolveLanguage(request.DefaultLanguage);
        var slug = await UniqueSlugAsync(SlugHelper.FromName(request.Name), ct);

        var user = new User
        {
            Email = email,
            FullName = request.OwnerFullName.Trim(),
            PreferredLanguage = request.OwnerLanguage is "ar" or "en" ? request.OwnerLanguage : null,
            IsActive = true,
        };
        user.PasswordHash = _passwords.HashPassword(user, request.OwnerPassword);
        await _users.AddAsync(user, ct);

        var organization = new Organization
        {
            Name = request.Name.Trim(),
            Slug = slug,
            DefaultLanguage = defaultLanguage,
            OwnerUserId = user.Id,
            CreatedBy = user.Id,
        };
        await _organizations.AddAsync(organization, ct);

        await _memberships.AddAsync(new OrganizationMembership
        {
            OrganizationId = organization.Id,
            UserId = user.Id,
            Status = "Active",
            JoinedAt = DateTime.UtcNow,
            CreatedBy = user.Id,
        }, ct);

        // Seed the four system roles + their permission grants.
        var permissionRows = await _permissions.ListAsync(null, 1, 500, cancellationToken: ct);
        var permissionByCode = permissionRows.Items.ToDictionary(p => p.Code, p => p.Id);
        var roleByName = new Dictionary<string, Role>();
        foreach (var roleName in RoleNames.All)
        {
            var role = new Role
            {
                OrganizationId = organization.Id,
                Name = roleName,
                Description = roleName switch
                {
                    RoleNames.Owner => "Organization owner. All permissions. Default approver.",
                    RoleNames.Admin => "Organization administrator. All permissions except deleting the organization.",
                    RoleNames.Member => "Can run workflows, ask the Knowledge Assistant, upload knowledge, manage own tasks.",
                    _ => "Read-only.",
                },
                IsSystem = true,
                CreatedBy = user.Id,
            };
            await _roles.AddAsync(role, ct);
            roleByName[roleName] = role;
        }

        foreach (var roleName in RoleNames.All)
        {
            var codes = PermissionCatalog.PermissionsForRole(roleName);
            foreach (var code in codes)
            {
                if (code == PermissionCatalog.All)
                {
                    // Owner holds "*": grant every catalog permission explicitly
                    // so role-permission reads never depend on wildcard expansion.
                    foreach (var permission in permissionRows.Items)
                    {
                        await _rolePermissions.AddAsync(new RolePermission
                        {
                            RoleId = roleByName[roleName].Id,
                            PermissionId = permission.Id,
                            GrantedBy = user.Id,
                        }, ct);
                    }
                }
                else if (permissionByCode.TryGetValue(code, out var permissionId))
                {
                    await _rolePermissions.AddAsync(new RolePermission
                    {
                        RoleId = roleByName[roleName].Id,
                        PermissionId = permissionId,
                        GrantedBy = user.Id,
                    }, ct);
                }
            }
        }

        await _userRoles.AddAsync(new UserRole
        {
            OrganizationId = organization.Id,
            UserId = user.Id,
            RoleId = roleByName[RoleNames.Owner].Id,
            AssignedBy = user.Id,
        }, ct);

        // Phase 4 (deviation from the Phase 3 handler): seed the nine
        // system agents + default configs + default tool grants for the
        // new org, so the agent engine works from the first login.
        await _agentSeeder.SeedAgentsAsync(organization.Id, user.Id, ct);

        await _organizations.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(bodyHash, organization.Id), ct);
        }

        await _audit.WriteAsync(
            "user.created", organization.Id, user.Id,
            entityType: "User", entityId: user.Id,
            detailsJson: JsonSerializer.Serialize(new { role = "Owner" }),
            ipAddress: request.IpAddress, cancellationToken: ct);
        await _audit.WriteAsync(
            "organization.updated", organization.Id, user.Id,
            entityType: "Organization", entityId: organization.Id,
            detailsJson: JsonSerializer.Serialize(new { action = "created" }),
            ipAddress: request.IpAddress, cancellationToken: ct);

        return await BuildResponseAsync(organization, email, request.IpAddress, ct);
    }

    private async Task<Result<CreateOrganizationResponse>> BuildResponseAsync(
        Organization organization, string email, string? ipAddress, CancellationToken ct)
    {
        // Fresh tokens on every response (a replay returns the same org/user,
        // not the same expired token pair — see handover phase3.md).
        var user = await _users.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (user is null)
        {
            return Result<CreateOrganizationResponse>.NotFound("User not found.");
        }

        var language = user.PreferredLanguage ?? organization.DefaultLanguage ?? "ar";
        var (accessToken, accessExpiresAt) = _jwt.CreateAccessToken(
            user, organization.Id, new[] { RoleNames.Owner }, new[] { PermissionCatalog.All }, language);
        var refresh = await _refreshTokens.CreateAsync(user.Id, ipAddress, TimeSpan.FromDays(30), ct);

        var userDto = new UserDto(user.Id, user.Email, user.FullName, organization.Id, RoleNames.Owner, language, user.CreatedAt);
        var auth = new AuthResponseDto(accessToken, accessExpiresAt, refresh.PlainToken, refresh.Token.ExpiresAt, userDto);
        return Result<CreateOrganizationResponse>.Success(new CreateOrganizationResponse(
            OrganizationMapper.ToDto(organization), auth));
    }

    private async Task<string> UniqueSlugAsync(string baseSlug, CancellationToken ct)
    {
        var slug = baseSlug;
        var attempt = 1;
        while (await _organizations.AnyUnfilteredAsync(o => o.Slug == slug, ct))
        {
            attempt++;
            slug = $"{baseSlug}-{attempt}";
        }

        return slug;
    }
}
