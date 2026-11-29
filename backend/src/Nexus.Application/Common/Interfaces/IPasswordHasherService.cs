using Nexus.Domain.Identity;

namespace Nexus.Application.Common.Interfaces;

/// <summary>Password hashing via the ASP.NET Core Identity hasher (PBKDF2).</summary>
public interface IPasswordHasherService
{
    string HashPassword(User user, string password);
    bool VerifyHashedPassword(User user, string hashedPassword, string providedPassword);
}
