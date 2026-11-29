using Xunit;
using Nexus.Application.Identity.Commands;
using Nexus.Application.Organizations.Commands;
using Nexus.Application.Organizations.Users.Commands;

namespace Nexus.Application.Tests;

/// <summary>FluentValidation validators for the Phase 3 commands. These run
/// in the MediatR pipeline (ValidationBehaviour) before any handler.</summary>
public sealed class ValidatorsTests
{
    [Fact]
    public void Login_RejectsBadEmail_AndEmptyPassword()
    {
        var validator = new LoginCommandValidator();

        Assert.False(validator.Validate(new LoginCommand("not-an-email", "Password1")).IsValid);
        Assert.False(validator.Validate(new LoginCommand("user@example.com", "")).IsValid);
        // NOTE: login does NOT enforce the password policy — a wrong password
        // fails in the handler with 401, not at validation.
        Assert.True(validator.Validate(new LoginCommand("user@example.com", "short")).IsValid);
        Assert.True(validator.Validate(new LoginCommand("user@example.com", "Password1")).IsValid);
    }

    [Fact]
    public void CreateOrganization_RejectsWeakOwnerPassword_AndBadLanguage()
    {
        var validator = new CreateOrganizationCommandValidator();

        var weakPassword = new CreateOrganizationCommand(
            "Acme", "ar", "owner@acme.example", "Owner", "weak", "ar");
        Assert.False(validator.Validate(weakPassword).IsValid);

        var badLanguage = new CreateOrganizationCommand(
            "Acme", "fr", "owner@acme.example", "Owner", "Password1", "ar");
        Assert.False(validator.Validate(badLanguage).IsValid);

        var valid = new CreateOrganizationCommand(
            "Acme", "ar", "owner@acme.example", "Owner", "Password1", "ar");
        Assert.True(validator.Validate(valid).IsValid);
    }

    [Fact]
    public void CreateOrganization_RejectsEmptyName_AndBadOwnerEmail()
    {
        var validator = new CreateOrganizationCommandValidator();

        Assert.False(validator.Validate(new CreateOrganizationCommand(
            "", "ar", "owner@acme.example", "Owner", "Password1", "ar")).IsValid);
        Assert.False(validator.Validate(new CreateOrganizationCommand(
            "Acme", "ar", "not-an-email", "Owner", "Password1", "ar")).IsValid);
    }

    [Fact]
    public void ChangePassword_RejectsSamePassword_AndWeakNewPassword()
    {
        var validator = new ChangePasswordCommandValidator();
        var userId = Guid.NewGuid();

        Assert.False(validator.Validate(new ChangePasswordCommand(userId, "OldPass1", "OldPass1")).IsValid);
        Assert.False(validator.Validate(new ChangePasswordCommand(userId, "OldPass1", "weak")).IsValid);
        Assert.True(validator.Validate(new ChangePasswordCommand(userId, "OldPass1", "NewPass2")).IsValid);
    }

    [Fact]
    public void InviteUser_RejectsUnknownRole_AndBadEmail()
    {
        var validator = new InviteUserCommandValidator();
        var orgId = Guid.NewGuid();
        var invitedBy = Guid.NewGuid();

        Assert.False(validator.Validate(new InviteUserCommand(
            orgId, "member@example.com", "Member", "SuperUser", "ar", invitedBy)).IsValid);
        Assert.False(validator.Validate(new InviteUserCommand(
            orgId, "not-an-email", "Member", "Member", "ar", invitedBy)).IsValid);
        Assert.True(validator.Validate(new InviteUserCommand(
            orgId, "member@example.com", "Member", "Member", "ar", invitedBy)).IsValid);
    }

    [Fact]
    public void AssignRole_RejectsUnknownRole()
    {
        var validator = new AssignRoleCommandValidator();

        Assert.False(validator.Validate(new AssignRoleCommand(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "SuperUser")).IsValid);
        Assert.True(validator.Validate(new AssignRoleCommand(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Member")).IsValid);
    }
}
