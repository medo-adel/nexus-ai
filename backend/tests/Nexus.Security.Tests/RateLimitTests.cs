using Xunit;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Nexus.Security.Tests;

/// <summary>
/// Phase 8: rate-limit + abuse verification with evidence (not just the
/// middleware's comment). Runs against its OWN factory with a tiny login
/// limit (3/min) so the test trips the limit quickly; the shared
/// NexusApiFactory keeps its 100/min test limit so other tests are not
/// affected. Verifies: the 4th login attempt in a minute is 429 with
/// code "rate_limited" + Retry-After: 60, and /health is never limited.
/// </summary>
public sealed class RateLimitTests : IClassFixture<RateLimitTests.LowLimitFactory>
{
    public sealed class LowLimitFactory : WebApplicationFactory<Program>
    {
        public string DatabaseName { get; } = "NexusRateLimitDb_" + Guid.NewGuid().ToString("N");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["NEXUS_TEST_USE_INMEMORY_DB"] = "true",
                    ["NEXUS_TEST_DB_NAME"] = DatabaseName,
                    ["Nexus:RateLimits:LoginPerMinute"] = "3",
                });
            });
        }
    }

    private readonly LowLimitFactory _factory;

    public RateLimitTests(LowLimitFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FourthLoginAttemptInAMinuteIs429WithRetryAfter()
    {
        var client = _factory.CreateClient();
        var login = new { email = "nobody@example.com", password = "WrongPass9" };

        // First 3 attempts reach the handler (401 — unknown user).
        for (var i = 0; i < 3; i++)
        {
            var attempt = await client.PostAsJsonAsync("/api/v1/auth/login", login);
            Assert.Equal(HttpStatusCode.Unauthorized, attempt.StatusCode);
        }

        // 4th attempt in the same minute is rate-limited, not authenticated.
        var limited = await client.PostAsJsonAsync("/api/v1/auth/login", login);
        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Equal("60", limited.Headers.GetValues("Retry-After").Single());
        var body = await limited.Content.ReadAsStringAsync();
        Assert.Contains("rate_limited", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HealthIsNeverRateLimited()
    {
        var client = _factory.CreateClient();
        for (var i = 0; i < 10; i++)
        {
            var response = await client.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }
}
