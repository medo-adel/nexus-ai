using Microsoft.AspNetCore.Identity;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Identity;

namespace Nexus.Infrastructure.Identity;

/// <summary>Password hashing via the ASP.NET Core Identity hasher (PBKDF2).</summary>
public sealed class PasswordHasherService : IPasswordHasherService
{
    private readonly PasswordHasher<User> _hasher = new();

    public string HashPassword(User user, string password)
    {
        return _hasher.HashPassword(user, password);
    }

    public bool VerifyHashedPassword(User user, string hashedPassword, string providedPassword)
    {
        return _hasher.VerifyHashedPassword(user, hashedPassword, providedPassword)
            == PasswordVerificationResult.Success;
    }
}
