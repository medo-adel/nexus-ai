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
/// Phase 8: permission-coverage tests for the endpoints the Phase 8
/// coverage script (infrastructure/scripts/phase8-endpoint-coverage.py)
/// found had NO HTTP-level test referencing their route. Every endpoint
/// already carried a permission policy in code; these tests prove the
/// policy is actually enforced over HTTP (403 for a role without the
/// permission, 404 for a missing resource under an authorised role, and
/// 401/202 where the auth endpoints define them). Runs against the real
/// API in-process (WebApplicationFactory + in-memory DB).
/// </summary>
public sealed class PermissionCoverageTests : IClassFixture<NexusApiFactory>
{
    private readonly NexusApiFactory _factory;

    public PermissionCoverageTests(NexusApiFactory factory)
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

    private async Task<(Guid UserId, string AccessToken)> SeedMemberAsync(Guid orgId, string slug, string role)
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
        return (user.Id, doc.RootElement.GetProperty("accessToken").GetString()!);
    }

    private HttpClient AuthenticatedClient(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<Guid> FirstAgentIdAsync(HttpClient authed, Guid orgId)
    {
        var list = await authed.GetAsync($"/api/v1/organizations/{orgId}/agents");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var doc = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        return Guid.Parse(doc.RootElement.GetProperty("items")[0].GetProperty("id").GetString()!);
    }

    [Fact]
    public async Task Agents_ByIdAndTypes_EnforceAgentsRead()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "cov-agents");
        var (_, memberToken) = await SeedMemberAsync(org.OrganizationId, "cov-agents", RoleNames.Member);
        var (_, viewerToken) = await SeedMemberAsync(org.OrganizationId, "cov-agents-v", RoleNames.Viewer);

        using var ownerClient = AuthenticatedClient(org.AccessToken);
        var agentId = await FirstAgentIdAsync(ownerClient, org.OrganizationId);

        using var viewerClient = AuthenticatedClient(viewerToken);
        var types = await viewerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/agents/types");
        Assert.Equal(HttpStatusCode.OK, types.StatusCode);
        var byId = await viewerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/agents/{agentId}");
        Assert.Equal(HttpStatusCode.OK, byId.StatusCode);
        var agentExecs = await viewerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/agents/{agentId}/executions");
        Assert.Equal(HttpStatusCode.OK, agentExecs.StatusCode);

        using var memberClient = AuthenticatedClient(memberToken);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await memberClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/agents/types")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await memberClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/agents/{agentId}")).StatusCode);

        // Write endpoints: member has no agents.update/configure/delete -> 403
        // (authorization runs before model binding, so an empty body is fine).
        Assert.Equal(HttpStatusCode.Forbidden,
            (await memberClient.PutAsJsonAsync($"/api/v1/organizations/{org.OrganizationId}/agents/{agentId}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await memberClient.PatchAsync($"/api/v1/organizations/{org.OrganizationId}/agents/{agentId}",
                JsonContent.Create(new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await memberClient.DeleteAsync($"/api/v1/organizations/{org.OrganizationId}/agents/{agentId}")).StatusCode);
    }

    [Fact]
    public async Task ExecutionLifecycleEndpoints_EnforcePermissions_And404WhenMissing()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "cov-exec");
        var (_, viewerToken) = await SeedMemberAsync(org.OrganizationId, "cov-exec", RoleNames.Viewer);
        var missing = Guid.NewGuid();

        using var viewerClient = AuthenticatedClient(viewerToken);
        var baseUrl = $"/api/v1/organizations/{org.OrganizationId}/executions/{missing}";
        Assert.Equal(HttpStatusCode.Forbidden, (await viewerClient.PostAsync($"{baseUrl}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewerClient.PostAsync($"{baseUrl}/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewerClient.PostAsync($"{baseUrl}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewerClient.PostAsync($"{baseUrl}/cancel", null)).StatusCode);

        using var ownerClient = AuthenticatedClient(org.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerClient.PostAsync($"{baseUrl}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerClient.PostAsync($"{baseUrl}/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerClient.PostAsync($"{baseUrl}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerClient.PostAsync($"{baseUrl}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.GetAsync($"{baseUrl}/steps/step-1")).StatusCode);
    }

    [Fact]
    public async Task KnowledgeEndpoints_EnforceReadUploadAskDelete()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "cov-know");
        var (_, viewerToken) = await SeedMemberAsync(org.OrganizationId, "cov-know", RoleNames.Viewer);
        var missing = Guid.NewGuid();

        using var viewerClient = AuthenticatedClient(viewerToken);
        var list = await viewerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/knowledge/documents");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        // Viewer cannot upload or ask.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.PostAsync($"/api/v1/organizations/{org.OrganizationId}/knowledge/documents", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.PostAsJsonAsync($"/api/v1/organizations/{org.OrganizationId}/knowledge/ask", new { })).StatusCode);

        using var ownerClient = AuthenticatedClient(org.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/knowledge/documents/{missing}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/knowledge/documents/{missing}/versions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/knowledge/documents/{missing}/chunks")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.DeleteAsync($"/api/v1/organizations/{org.OrganizationId}/knowledge/documents/{missing}")).StatusCode);
        // Ask with an empty body reaches the handler (not a 403): validation fails with 400.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await ownerClient.PostAsJsonAsync($"/api/v1/organizations/{org.OrganizationId}/knowledge/ask", new { })).StatusCode);
    }

    [Fact]
    public async Task MemoryAndConversationEndpoints_EnforceReadDelete()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "cov-mem");
        var (_, memberToken) = await SeedMemberAsync(org.OrganizationId, "cov-mem", RoleNames.Member);
        var (_, viewerToken) = await SeedMemberAsync(org.OrganizationId, "cov-mem-v", RoleNames.Viewer);
        var missing = Guid.NewGuid();

        using var memberClient = AuthenticatedClient(memberToken);
        Assert.Equal(HttpStatusCode.OK,
            (await memberClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await memberClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/memory/entries")).StatusCode);

        using var viewerClient = AuthenticatedClient(viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.DeleteAsync($"/api/v1/organizations/{org.OrganizationId}/conversations/{missing}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.DeleteAsync($"/api/v1/organizations/{org.OrganizationId}/memory/entries/{missing}")).StatusCode);

        using var ownerClient = AuthenticatedClient(org.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.DeleteAsync($"/api/v1/organizations/{org.OrganizationId}/conversations/{missing}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.DeleteAsync($"/api/v1/organizations/{org.OrganizationId}/memory/entries/{missing}")).StatusCode);
    }

    [Fact]
    public async Task OrganizationWriteEndpoints_RequireOwnerOrAdmin()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "cov-org");
        var (_, memberToken) = await SeedMemberAsync(org.OrganizationId, "cov-org", RoleNames.Member);

        using var memberClient = AuthenticatedClient(memberToken);
        Assert.Equal(HttpStatusCode.OK,
            (await memberClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await memberClient.PutAsJsonAsync($"/api/v1/organizations/{org.OrganizationId}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await memberClient.PatchAsync($"/api/v1/organizations/{org.OrganizationId}/settings",
                JsonContent.Create(new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await memberClient.DeleteAsync($"/api/v1/organizations/{org.OrganizationId}")).StatusCode);
    }

    [Fact]
    public async Task AssignEndpoints_EnforceTheirPermissions()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "cov-assign");
        var (_, memberToken) = await SeedMemberAsync(org.OrganizationId, "cov-assign", RoleNames.Member);
        var (_, viewerToken) = await SeedMemberAsync(org.OrganizationId, "cov-assign-v", RoleNames.Viewer);
        var missing = Guid.NewGuid();

        using var memberClient = AuthenticatedClient(memberToken);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await memberClient.PostAsJsonAsync(
                $"/api/v1/organizations/{org.OrganizationId}/users/{org.OwnerId}/roles", new { })).StatusCode);

        using var viewerClient = AuthenticatedClient(viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.PostAsJsonAsync(
                $"/api/v1/organizations/{org.OrganizationId}/tasks/{missing}/assign", new { })).StatusCode);

        using var ownerClient = AuthenticatedClient(org.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.PostAsJsonAsync(
                $"/api/v1/organizations/{org.OrganizationId}/tasks/{missing}/assign", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.PatchAsync($"/api/v1/organizations/{org.OrganizationId}/tools/email",
                JsonContent.Create(new { }))).StatusCode);
    }

    [Fact]
    public async Task WorkflowExecute_AndApprovalAudit_EnforcePermissions()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "cov-wf");
        var (_, viewerToken) = await SeedMemberAsync(org.OrganizationId, "cov-wf", RoleNames.Viewer);
        var missing = Guid.NewGuid();

        using var viewerClient = AuthenticatedClient(viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await viewerClient.PostAsJsonAsync(
                $"/api/v1/organizations/{org.OrganizationId}/workflows/{missing}/execute", new { })).StatusCode);

        using var ownerClient = AuthenticatedClient(org.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.PostAsJsonAsync(
                $"/api/v1/organizations/{org.OrganizationId}/workflows/{missing}/execute", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/approvals/{missing}/audit")).StatusCode);
    }

    [Fact]
    public async Task AuthLifecycleEndpoints_BehaveAsContracted()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "cov-auth");

        // Forgot-password is unauthenticated and always 202 (never reveals whether the email exists).
        var forgot = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email = "nobody@example.com" });
        Assert.Equal(HttpStatusCode.Accepted, forgot.StatusCode);

        // Reset with a bogus token -> 401.
        var reset = await client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new { token = "bogus-token", newPassword = "NewPass1234" });
        Assert.Equal(HttpStatusCode.Unauthorized, reset.StatusCode);

        using var ownerClient = AuthenticatedClient(org.AccessToken);
        // Logout-all revokes refresh tokens -> 200.
        var logoutAll = await ownerClient.PostAsync("/api/v1/auth/logout-all", null);
        Assert.Equal(HttpStatusCode.OK, logoutAll.StatusCode);
        // Change-password with the wrong current password -> 401.
        var change = await ownerClient.PostAsJsonAsync("/api/v1/auth/change-password",
            new { currentPassword = "WrongPass9", newPassword = "NewPass1234" });
        Assert.Equal(HttpStatusCode.Unauthorized, change.StatusCode);
    }
}
