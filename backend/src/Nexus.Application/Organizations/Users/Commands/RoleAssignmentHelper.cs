using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Domain.Authorization;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Organizations.Users.Commands;

/// <summary>
/// Shared role-assignment rules (§5.9, §5.11): a role change may never remove
/// the last Owner, and the Owner's own role may never be changed by anyone.
/// Returns an error message when the change is refused, otherwise null.
/// </summary>
public static class RoleAssignmentHelper
{
    public static async Task<string?> ReplaceRoleAsync(
        IRepository<UserRole> userRoles,
        IRepository<Role> roles,
        Guid organizationId,
        Guid targetUserId,
        string newRoleName,
        Guid actorUserId,
        CancellationToken ct)
    {
        if (!RoleNames.All.Contains(newRoleName))
        {
            return $"Unknown role '{newRoleName}'.";
        }

        var targetRole = await roles.FirstOrDefaultAsync(
            r => r.OrganizationId == organizationId && r.Name == newRoleName, ct);
        if (targetRole is null)
        {
            return $"Role '{newRoleName}' does not exist in this organization.";
        }

        var currentAssignments = await userRoles.ListAsync(
            ur => ur.OrganizationId == organizationId && ur.UserId == targetUserId,
            1, 100, cancellationToken: ct);
        var currentRoleIds = currentAssignments.Items.Select(ur => ur.RoleId).ToHashSet();
        var currentRoles = await roles.ListAsync(
            r => currentRoleIds.Contains(r.Id) && r.OrganizationId == organizationId,
            1, 100, cancellationToken: ct);
        var currentRoleNames = currentRoles.Items.Select(r => r.Name).ToList();

        // Re-assigning the role the user already holds is a no-op.
        if (currentRoleNames.Count == 1 && currentRoleNames[0] == newRoleName)
        {
            return null;
        }

        if (currentRoleNames.Contains(RoleNames.Owner) && newRoleName != RoleNames.Owner)
        {
            // Changing the Owner's role: forbidden unless another Owner remains.
            // In v1 there is exactly one Owner per org (the creator); removing
            // that role would leave the org ownerless.
            return "The Owner's role cannot be changed.";
        }

        if (newRoleName == RoleNames.Owner)
        {
            // Ownership transfer is not offered in v1 (no endpoint); assigning
            // Owner to a second user would break the single-owner invariant.
            return "Ownership cannot be transferred in v1.";
        }

        foreach (var assignment in currentAssignments.Items)
        {
            assignment.IsDeleted = true;
            userRoles.Update(assignment);
        }

        await userRoles.AddAsync(new UserRole
        {
            OrganizationId = organizationId,
            UserId = targetUserId,
            RoleId = targetRole.Id,
            AssignedBy = actorUserId,
        }, ct);

        return null;
    }

    /// <summary>True when the user is the organization's only Owner.</summary>
    public static async Task<bool> IsLastOwnerAsync(
        IRepository<UserRole> userRoles,
        IRepository<Role> roles,
        Guid organizationId,
        Guid userId,
        CancellationToken ct)
    {
        var ownerRole = await roles.FirstOrDefaultAsync(
            r => r.OrganizationId == organizationId && r.Name == RoleNames.Owner, ct);
        if (ownerRole is null)
        {
            return false;
        }

        var owners = await userRoles.ListAsync(
            ur => ur.OrganizationId == organizationId && ur.RoleId == ownerRole.Id,
            1, 100, cancellationToken: ct);
        return owners.Items.Count == 1 && owners.Items[0].UserId == userId;
    }
}
