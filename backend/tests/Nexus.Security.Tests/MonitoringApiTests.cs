using Xunit;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Authorization;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Security.Tests;

/// <summary>
/// Phase 8: Monitoring API (§14) — the gap-fill endpoints.
/// Runs against the real API in-process (WebApplicationFactory +
/// in-memory DB). The authenticated health endpoint probes real
/// dependencies, so the test asserts shape + 200, not "healthy"
/// (nothing is running in the test VM).
/// </summary>
public sealed class MonitoringApiTests : IClassFixture<NexusApiFactory>
{
    private readonly NexusApiFactory _factory;

    public MonitoringApiTests(NexusApiFactory factory)
    {
        _factory = factory;
    }

    private sealed record OrgFixture(Guid OrganizationId, Guid OwnerId, string AccessToken);

    private static async Task<OrgFixture> CreateOrgAsync(HttpClient client, string slug)
    {
        var response = await client.PostAsJsonAsync("/api/v1/organizations", new
        {
            name = "Org " + slug,
            defaultLanguage = "ar",
            owner = new
            {
                email = $"owner-{slug}@example.com",
                fullName = "Org " + slug + " Owner",
                password = "Owner1234",
                language = "ar",
            },
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        return new OrgFixture(
            Guid.Parse(root.GetProperty("organization").GetProperty("id").GetString()!),
            Guid.Parse(root.GetProperty("auth").GetProperty("user").GetProperty("id").GetString()!),
            root.GetProperty("auth").GetProperty("accessToken").GetString()!);
    }

    private async Task<string> SeedMemberTokenAsync(Guid orgId, string slug, string role)
    {
        using var scope = _factory.Services.CreateScope();
        var provider = scope.ServiceProvider;
        var ctx = provider.GetRequiredService<NexusDbContext>();
        var hasher = provider.GetRequiredService<IPasswordHasherService>();

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = $"member-{slug}@example.com",
            FullName = $"Member {slug}",
            IsActive = true,
            EmailConfirmed = true,
        };
        user.PasswordHash = hasher.HashPassword(user, "Member1234");
        ctx.Users.Add(user);

        var roleRow = await ctx.Roles.IgnoreQueryFilters()
            .FirstAsync(r => r.OrganizationId == orgId && r.Name == role);
        ctx.OrganizationMemberships.Add(new OrganizationMembership
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            UserId = user.Id,
            Status = "Active",
            JoinedAt = DateTime.UtcNow,
        });
        ctx.UserRoles.Add(new UserRole
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            UserId = user.Id,
            RoleId = roleRow.Id,
        });
        await ctx.SaveChangesAsync();

        using var client = _factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = user.Email,
            password = "Member1234",
        });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var doc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("accessToken").GetString()!;
    }

    private HttpClient AuthenticatedClient(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Overview_RequiresAuth_AndMonitoringRead()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "mon-overview");
        var memberToken = await SeedMemberTokenAsync(org.OrganizationId, "mon-overview", RoleNames.Member);
        var viewerToken = await SeedMemberTokenAsync(org.OrganizationId, "mon-overview-v", RoleNames.Viewer);

        // No token -> 401.
        var anon = await client.GetAsync($"/api/v1/organizations/{org.OrganizationId}/monitoring/overview");
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);

        // Member has no monitoring.read -> 403.
        using var memberClient = AuthenticatedClient(memberToken);
        var member = await memberClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/monitoring/overview");
        Assert.Equal(HttpStatusCode.Forbidden, member.StatusCode);

        // Viewer has monitoring.read -> 200 with the §14.1 shape.
        using var viewerClient = AuthenticatedClient(viewerToken);
        var viewer = await viewerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/monitoring/overview");
        Assert.Equal(HttpStatusCode.OK, viewer.StatusCode);
        using var doc = JsonDocument.Parse(await viewer.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal(org.OrganizationId.ToString(), root.GetProperty("organizationId").GetString());
        Assert.True(root.TryGetProperty("executions", out _));
        Assert.True(root.TryGetProperty("tokenUsage", out _));
        Assert.Equal(0, root.GetProperty("costEstimate").GetProperty("amount").GetDecimal());
        Assert.Equal("local-compute", root.GetProperty("costEstimate").GetProperty("basis").GetString());
        Assert.True(root.TryGetProperty("approvals", out _));
        Assert.True(root.TryGetProperty("knowledge", out _));
        Assert.True(root.TryGetProperty("agents", out _));
    }

    [Fact]
    public async Task Overview_CrossOrg_Returns403_Not404()
    {
        using var client = _factory.CreateClient();
        var orgA = await CreateOrgAsync(client, "mon-xa");
        var orgB = await CreateOrgAsync(client, "mon-xb");

        using var authed = AuthenticatedClient(orgA.AccessToken);
        var response = await authed.GetAsync($"/api/v1/organizations/{orgB.OrganizationId}/monitoring/overview");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AuditLog_ListsRealAuditRows_IncludingLogin()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "mon-audit");

        // An explicit login writes an auth.login audit row.
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = "owner-mon-audit@example.com",
            password = "Owner1234",
        });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        using var authed = AuthenticatedClient(org.AccessToken);
        var response = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/monitoring/audit-log?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.True(root.GetProperty("totalItems").GetInt32() >= 1);
        var actions = root.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("action").GetString()).ToHashSet();
        Assert.Contains("auth.login", actions);
        var first = root.GetProperty("items")[0];
        Assert.Equal("user", first.GetProperty("actorType").GetString());
        Assert.True(first.TryGetProperty("createdAt", out _));

        // Filter by action narrows to the login rows only.
        var filtered = await authed.GetAsync(
            $"/api/v1/organizations/{org.OrganizationId}/monitoring/audit-log?filter=action:auth.login");
        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        using var filteredDoc = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
        Assert.All(
            filteredDoc.RootElement.GetProperty("items").EnumerateArray(),
            item => Assert.Equal("auth.login", item.GetProperty("action").GetString()));

        // One entry by id, same shape.
        var entryId = root.GetProperty("items")[0].GetProperty("id").GetString();
        var single = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/monitoring/audit-log/{entryId}");
        Assert.Equal(HttpStatusCode.OK, single.StatusCode);

        // Another org's REAL entry id -> 404, never a leak.
        var otherOrg = await CreateOrgAsync(client, "mon-audit-b");
        var otherLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = "owner-mon-audit-b@example.com",
            password = "Owner1234",
        });
        Assert.Equal(HttpStatusCode.OK, otherLogin.StatusCode);
        using var otherAuthed = AuthenticatedClient(otherOrg.AccessToken);
        var otherList = await otherAuthed.GetAsync(
            $"/api/v1/organizations/{otherOrg.OrganizationId}/monitoring/audit-log?page=1&pageSize=1");
        Assert.Equal(HttpStatusCode.OK, otherList.StatusCode);
        using var otherDoc = JsonDocument.Parse(await otherList.Content.ReadAsStringAsync());
        var otherEntryId = otherDoc.RootElement.GetProperty("items")[0].GetProperty("id").GetString();
        var cross = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/monitoring/audit-log/{otherEntryId}");
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
    }

    [Fact]
    public async Task StatsEndpoints_Return200_ForViewer()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "mon-stats");
        var viewerToken = await SeedMemberTokenAsync(org.OrganizationId, "mon-stats", RoleNames.Viewer);

        using var viewerClient = AuthenticatedClient(viewerToken);
        var execStats = await viewerClient.GetAsync(
            $"/api/v1/organizations/{org.OrganizationId}/monitoring/executions/stats?groupBy=day");
        Assert.Equal(HttpStatusCode.OK, execStats.StatusCode);
        using var execDoc = JsonDocument.Parse(await execStats.Content.ReadAsStringAsync());
        Assert.Equal("day", execDoc.RootElement.GetProperty("groupBy").GetString());
        Assert.True(execDoc.RootElement.TryGetProperty("points", out _));

        var agentStats = await viewerClient.GetAsync(
            $"/api/v1/organizations/{org.OrganizationId}/monitoring/agents/stats");
        Assert.Equal(HttpStatusCode.OK, agentStats.StatusCode);
        using var agentDoc = JsonDocument.Parse(await agentStats.Content.ReadAsStringAsync());
        Assert.True(agentDoc.RootElement.TryGetProperty("agents", out _));
    }

    [Fact]
    public async Task AuthenticatedHealth_Returns200_WithAllSixChecks()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "mon-health");

        // Unauthenticated -> 401 (unlike the liveness /health endpoint).
        var anon = await client.GetAsync($"/api/v1/organizations/{org.OrganizationId}/monitoring/health");
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);

        using var authed = AuthenticatedClient(org.AccessToken);
        var response = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/monitoring/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var status = root.GetProperty("status").GetString();
        Assert.Contains(status, new[] { "healthy", "degraded", "unhealthy" });
        var checks = root.GetProperty("checks");
        foreach (var key in new[] { "sqlServer", "redis", "rabbitMq", "ollama", "qdrant", "aiService" })
        {
            Assert.True(checks.TryGetProperty(key, out _), $"missing check {key}");
        }
    }
}
