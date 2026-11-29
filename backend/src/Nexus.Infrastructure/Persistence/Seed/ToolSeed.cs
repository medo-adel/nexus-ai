using System.Security.Cryptography;
using Nexus.Domain.Agents;

namespace Nexus.Infrastructure.Persistence.Seed;

/// <summary>
/// Seeds the global tool catalog (docs/database/02-entities.md §6.3).
/// Runtime seeding (like PermissionSeed): deterministic GUIDs from the
/// tool code (SHA-256, first 16 bytes), so a re-run is idempotent.
/// Called once at API startup and from test setup.
/// </summary>
public static class ToolSeed
{
    public static Guid IdForCode(string code)
    {
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"nexus:tool:{code}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    public static async Task SeedAsync(NexusDbContext context, CancellationToken ct = default)
    {
        foreach (var code in ToolCodes.All)
        {
            var id = IdForCode(code);
            var existing = await context.Tools.FindAsync(new object[] { id }, ct);
            if (existing is null)
            {
                context.Tools.Add(new Tool
                {
                    Id = id,
                    Code = code,
                    Name = ToolCodes.Name(code),
                    Description = ToolCodes.Description(code),
                    Category = ToolCodes.Category(code),
                    IsReadOnly = ToolCodes.IsReadOnly(code),
                    RequiresApproval = ToolCodes.RequiresApproval(code),
                });
            }
        }

        await context.SaveChangesAsync(ct);
    }
}
