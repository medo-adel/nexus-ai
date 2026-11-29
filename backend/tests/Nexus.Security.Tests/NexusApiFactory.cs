using Xunit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Nexus.Security.Tests;

/// <summary>
/// In-process test server for the real API, backed by the EF Core in-memory
/// provider (NEXUS_TEST_USE_INMEMORY_DB=true) — no Docker / SQL Server.
/// The login rate limit is raised for tests: many logins run in one minute
/// from the same test-client IP, and the 5/min production limit would
/// otherwise 429 the tests themselves. The limit itself is covered by
/// RateLimitTests (own factory, 3/min limit) — see that file, Phase 8.
/// </summary>
public sealed class NexusApiFactory : WebApplicationFactory<Program>
{
    public string DatabaseName { get; } = "NexusSecurityDb_" + Guid.NewGuid().ToString("N");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["NEXUS_TEST_USE_INMEMORY_DB"] = "true",
                ["NEXUS_TEST_DB_NAME"] = DatabaseName,
                ["Nexus:RateLimits:LoginPerMinute"] = "100",
            });
        });
    }
}
