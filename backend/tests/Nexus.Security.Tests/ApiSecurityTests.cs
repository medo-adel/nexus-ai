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
/// API-level security tests (Phase 3 exit criteria): cross-tenant access
/// is rejected with 403 (never 404), role/permission checks are enforced
/// server-side, refresh rotation works end-to-end. Runs against the real
/// API in-process via WebApplicationFactory + in-memory DB.
/// </summary>
public sealed class ApiSecurityTests : IClassFixture<NexusApiFactory>
{
    private readonly NexusApiFactory _factory;

    public ApiSecurityTests(NexusApiFactory factory)
    {
        _factory = factory;
    }

    private sealed record OrgFixture(
        Guid OrganizationId, Guid OwnerId, string AccessToken, string RefreshToken);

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
            root.GetProperty("auth").GetProperty("accessToken").GetString()!,
            root.GetProperty("auth").GetProperty("refreshToken").GetString()!);
    }

    private static async Task<(string AccessToken, string RefreshToken)> LoginAsync(
        HttpClient client, string email, string password)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email,
            password,
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        return (
            root.GetProperty("accessToken").GetString()!,
            root.GetProperty("refreshToken").GetString()!);
    }

    private HttpClient AuthenticatedClient(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Seeds a user with a password directly in the test DB (the
    /// invite flow has no accept endpoint in v1, so tests seed members).</summary>
    private async Task<Guid> SeedUserAsync(Guid orgId, string email, string password, string role)
    {
        using var scope = _factory.Services.CreateScope();
        var provider = scope.ServiceProvider;
        var ctx = provider.GetRequiredService<NexusDbContext>();
        var hasher = provider.GetRequiredService<IPasswordHasherService>();

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = email,
            FullName = email,
            IsActive = true,
            EmailConfirmed = true,
        };
        user.PasswordHash = hasher.HashPassword(user, password);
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
        return user.Id;
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("error").GetProperty("code").GetString();
        }
        catch
        {
            return null;
        }
    }

    [Fact]
    public async Task Health_Returns200()
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_Me_Returns401()
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/v1/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Login_WrongPassword_Returns401()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "wrongpw");

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = $"owner-wrongpw@example.com",
            password = "WrongPass9",
        });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", await ErrorCodeAsync(response));
        _ = org;
    }

    [Fact]
    public async Task CreateOrg_ThenLogin_ThenMe_Works()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "smoke");

        var (accessToken, _) = await LoginAsync(client, "owner-smoke@example.com", "Owner1234");

        using var authed = AuthenticatedClient(accessToken);
        var me = await authed.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        using var doc = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
        Assert.Equal(org.OwnerId.ToString(), doc.RootElement.GetProperty("id").GetString());
        Assert.Equal("Owner", doc.RootElement.GetProperty("role").GetString());
    }

    [Fact]
    public async Task CrossTenant_GetOrg_Returns403_Not404()
    {
        using var client = _factory.CreateClient();
        var orgA = await CreateOrgAsync(client, "xt-a");
        var orgB = await CreateOrgAsync(client, "xt-b");

        using var clientA = AuthenticatedClient(orgA.AccessToken);
        var response = await clientA.GetAsync($"/api/v1/organizations/{orgB.OrganizationId}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task CrossTenant_ListUsers_Returns403()
    {
        using var client = _factory.CreateClient();
        var orgA = await CreateOrgAsync(client, "xt-list-a");
        var orgB = await CreateOrgAsync(client, "xt-list-b");

        using var clientA = AuthenticatedClient(orgA.AccessToken);
        var response = await clientA.GetAsync($"/api/v1/organizations/{orgB.OrganizationId}/users");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task CrossTenant_PatchUser_Returns403()
    {
        using var client = _factory.CreateClient();
        var orgA = await CreateOrgAsync(client, "xt-patch-a");
        var orgB = await CreateOrgAsync(client, "xt-patch-b");

        using var clientA = AuthenticatedClient(orgA.AccessToken);
        var response = await clientA.PatchAsJsonAsync(
            $"/api/v1/organizations/{orgB.OrganizationId}/users/{orgB.OwnerId}",
            new { fullName = "Hijacked" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Member_CannotInviteUser_Returns403()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "member-invite");
        await SeedUserAsync(org.OrganizationId, "member-invite@example.com", "Member1234", RoleNames.Member);

        var (memberToken, _) = await LoginAsync(client, "member-invite@example.com", "Member1234");

        using var memberClient = AuthenticatedClient(memberToken);
        var response = await memberClient.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/users/invite",
            new { email = "new@example.com", fullName = "New", role = "Member", language = "ar" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Member_CannotListRoles_Returns403()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "member-roles");
        await SeedUserAsync(org.OrganizationId, "member-roles@example.com", "Member1234", RoleNames.Member);

        var (memberToken, _) = await LoginAsync(client, "member-roles@example.com", "Member1234");

        using var memberClient = AuthenticatedClient(memberToken);
        var response = await memberClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/roles");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Viewer_CanGetOwnRecord_ButCannotListUsers()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "viewer");
        var viewerId = await SeedUserAsync(org.OrganizationId, "viewer@example.com", "Member1234", RoleNames.Viewer);

        var (viewerToken, _) = await LoginAsync(client, "viewer@example.com", "Member1234");

        using var viewerClient = AuthenticatedClient(viewerToken);
        var own = await viewerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/users/{viewerId}");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);

        var list = await viewerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/users");
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);

        var other = await viewerClient.GetAsync($"/api/v1/organizations/{org.OrganizationId}/users/{org.OwnerId}");
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
    }

    [Fact]
    public async Task Refresh_Rotation_CanBeUsedRepeatedly()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "refresh-chain");
        var (_, refreshToken) = await LoginAsync(client, "owner-refresh-chain@example.com", "Owner1234");

        // Normal rotation chains: each new token rotates to the next.
        var first = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstDoc = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var token2 = firstDoc.RootElement.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(refreshToken, token2);

        var second = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = token2 });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        _ = org;
    }

    [Fact]
    public async Task Refresh_ReuseOfOldToken_RevokesWholeFamily()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "refresh");
        var (_, refreshToken) = await LoginAsync(client, "owner-refresh@example.com", "Owner1234");

        // First rotation succeeds and returns a NEW refresh token.
        var first = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstDoc = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var newRefreshToken = firstDoc.RootElement.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(refreshToken, newRefreshToken);

        // The OLD token is now dead: presenting it again is reuse -> 401,
        // and the reuse revokes the WHOLE family, so even the fresh token
        // that came out of the first rotation is now dead.
        var reuse = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        Assert.Equal("refresh_token_invalid", await ErrorCodeAsync(reuse));

        var familyDead = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = newRefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, familyDead.StatusCode);
        Assert.Equal("refresh_token_invalid", await ErrorCodeAsync(familyDead));
        _ = org;
    }

    [Fact]
    public async Task Logout_RevokesToken_RefreshThenFails()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "logout");
        var (accessToken, refreshToken) = await LoginAsync(client, "owner-logout@example.com", "Owner1234");

        using var authed = AuthenticatedClient(accessToken);
        var logout = await authed.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var refresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        Assert.Equal("refresh_token_invalid", await ErrorCodeAsync(refresh));
        _ = org;
    }
}
