using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Nexus.Infrastructure.Persistence;

/// <summary>
/// Design-time factory for `dotnet ef` commands. Reads the connection string
/// from NEXUS_SQLSERVER_CONNECTION, ConnectionStrings__NexusDb, or the local
/// default — never a hardcoded secret.
/// </summary>
public sealed class NexusDbContextFactory : IDesignTimeDbContextFactory<NexusDbContext>
{
    public NexusDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__NexusDb")
            ?? Environment.GetEnvironmentVariable("NEXUS_SQLSERVER_CONNECTION")
            ?? "Server=localhost,1433;Database=NexusDb;Trusted_Connection=True;TrustServerCertificate=True";

        var options = new DbContextOptionsBuilder<NexusDbContext>()
            .UseSqlServer(connectionString)
            .Options;
        return new NexusDbContext(options);
    }
}
