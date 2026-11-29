using System.Security.Cryptography;
using Nexus.Domain.Authorization;

namespace Nexus.Infrastructure.Persistence.Seed;

/// <summary>
/// Seeds the global permission catalog (docs/database/02-entities.md §5.5).
/// Runtime seeding, not HasData: the catalog is data, and HasData would bake
/// 45 literal GUIDs into the hand-written initial migration. Deterministic
/// GUIDs are derived from the permission code (SHA-256, first 16 bytes), so
/// a re-run produces the same rows and the seed is idempotent.
/// Called once at API startup and from test setup.
/// </summary>
public static class PermissionSeed
{
    /// <summary>Deterministic GUID for a permission code (stable across runs).</summary>
    public static Guid IdForCode(string code)
    {
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"nexus:permission:{code}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    public static async Task SeedAsync(NexusDbContext context, CancellationToken ct = default)
    {
        foreach (var (code, name, module) in PermissionCatalog.AllPermissions)
        {
            var id = IdForCode(code);
            var existing = await context.Permissions.FindAsync(new object[] { id }, ct);
            if (existing is null)
            {
                context.Permissions.Add(new Permission
                {
                    Id = id,
                    Code = code,
                    Name = name,
                    Module = module,
                    Description = $"{name} ({module}).",
                });
            }
        }

        await context.SaveChangesAsync(ct);
    }
}
