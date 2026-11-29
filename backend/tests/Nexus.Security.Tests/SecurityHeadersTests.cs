using Xunit;
using System.Net;

namespace Nexus.Security.Tests;

/// <summary>
/// Phase 8: the security-headers middleware must stamp every response
/// (including unauthenticated ones like /health) with the hardening
/// headers. /health needs no auth, so this test needs no org fixture.
/// </summary>
public sealed class SecurityHeadersTests : IClassFixture<NexusApiFactory>
{
    private readonly NexusApiFactory _factory;

    public SecurityHeadersTests(NexusApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HealthResponseCarriesSecurityHeaders()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "default-src 'none'; frame-ancestors 'none'",
            response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
    }

    [Fact]
    public async Task NotFoundResponseCarriesSecurityHeaders()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/v1/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.Contains("Content-Security-Policy"));
        Assert.True(response.Headers.Contains("X-Content-Type-Options"));
    }
}
