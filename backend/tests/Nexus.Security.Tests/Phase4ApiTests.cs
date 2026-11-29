using Xunit;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;
using Nexus.Domain.Identity;
using Nexus.Domain.Organizations;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Security.Tests;

/// <summary>
/// Phase 4 API tests: agent seeding at org creation, agent CRUD
/// authorisation, execution lifecycle, approval decide, cross-tenant
/// isolation. Runs against the real API in-process (WebApplicationFactory
/// + in-memory DB). RabbitMQ / AI service are NOT running in tests: the
/// outbox relay and event consumer log and retry, and execution start
/// still returns 202 (async accept).
/// </summary>
public sealed class Phase4ApiTests : IClassFixture<NexusApiFactory>
{
    private readonly NexusApiFactory _factory;

    public Phase4ApiTests(NexusApiFactory factory)
    {
        _factory = factory;
    }

    private sealed record OrgFixture(
        Guid OrganizationId, Guid OwnerId, string AccessToken);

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

    private HttpClient AuthenticatedClient(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<(Guid UserId, string AccessToken)> SeedMemberAsync(
        Guid orgId, string slug, string role)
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
    public async Task OrgCreation_SeedsNineAgents_ListReturnsThem()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p4-agents");

        using var authed = AuthenticatedClient(org.AccessToken);
        var response = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/agents");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(9, items.GetArrayLength());
        var types = items.EnumerateArray().Select(a => a.GetProperty("agentType").GetString()).ToHashSet();
        Assert.Contains("supervisor", types);
        Assert.Contains("research", types);
        Assert.Contains("documentation", types);
    }

    [Fact]
    public async Task Tools_ListReturnsThreeTools()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p4-tools");

        using var authed = AuthenticatedClient(org.AccessToken);
        var response = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/tools");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var tools = doc.RootElement.GetProperty("tools");
        Assert.Equal(3, tools.GetArrayLength());
        Assert.Equal("web_search", tools[0].GetProperty("tool").GetString());
        Assert.Equal("email", tools[1].GetProperty("tool").GetString());
        Assert.Equal("database_readonly", tools[2].GetProperty("tool").GetString());
    }

    [Fact]
    public async Task Member_CannotCreateOrListAgents_Forbidden()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p4-member");
        var (_, memberToken) = await SeedMemberAsync(org.OrganizationId, "p4-member", "Member");

        using var authed = AuthenticatedClient(memberToken);
        var list = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/agents");
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);

        var create = await authed.PostAsJsonAsync($"/api/v1/organizations/{org.OrganizationId}/agents", new
        {
            agentType = "analyst",
            name = "Analyst",
            status = "Active",
            llm = new { provider = "ollama", model = "qwen2.5-coder:7b", temperature = 0.2m, maxTokens = 4096 },
            tools = Array.Empty<object>(),
            memory = new { conversationEnabled = true, workingMemoryEnabled = true, longTermMemoryEnabled = false, episodicMemoryEnabled = false, semanticMemoryEnabled = false },
            limits = new { tokenBudget = 50000, timeoutSeconds = 300, maxRetries = 2, maxIterations = 50 },
            structuredOutput = new { enabled = true, schemaName = (string?)null },
        });
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }

    [Fact]
    public async Task Execution_Start_Returns202_AndIdempotencyKey_ReplaysSameExecution()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p4-exec");

        using var authed = AuthenticatedClient(org.AccessToken);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/organizations/{org.OrganizationId}/executions")
        {
            Content = JsonContent.Create(new
            {
                task = "Research the market and write a short summary.",
                language = "ar",
                priority = "normal",
            }),
        };
        request.Headers.Add("Idempotency-Key", "exec-key-1");
        var first = await authed.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        using var firstDoc = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var executionId = firstDoc.RootElement.GetProperty("id").GetString();
        Assert.Equal("queued", firstDoc.RootElement.GetProperty("status").GetString());

        // Replay with the same key: same execution id, still 202.
        var replay = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/organizations/{org.OrganizationId}/executions")
        {
            Content = JsonContent.Create(new { task = "A different task.", language = "ar" }),
        };
        replay.Headers.Add("Idempotency-Key", "exec-key-1");
        var second = await authed.SendAsync(replay);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        using var secondDoc = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.Equal(executionId, secondDoc.RootElement.GetProperty("id").GetString());

        // The execution is visible via GET.
        var get = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/executions/{executionId}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
    }

    [Fact]
    public async Task Execution_Cancel_Twice_SecondReturns409()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p4-cancel");

        using var authed = AuthenticatedClient(org.AccessToken);
        var start = await authed.PostAsJsonAsync($"/api/v1/organizations/{org.OrganizationId}/executions", new
        {
            task = "Cancel me.",
            language = "en",
        });
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        using var startDoc = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        var executionId = startDoc.RootElement.GetProperty("id").GetString();

        var cancel = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/executions/{executionId}/cancel", new { reason = "No longer needed." });
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        using var cancelDoc = JsonDocument.Parse(await cancel.Content.ReadAsStringAsync());
        Assert.Equal("cancelled", cancelDoc.RootElement.GetProperty("status").GetString());

        var again = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/executions/{executionId}/cancel", new { reason = "Again." });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("conflict", await ErrorCodeAsync(again));
    }

    [Fact]
    public async Task Execution_Pause_WhenNotRunning_Returns409()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p4-pause");

        using var authed = AuthenticatedClient(org.AccessToken);
        var start = await authed.PostAsJsonAsync($"/api/v1/organizations/{org.OrganizationId}/executions", new
        {
            task = "Pause me.",
            language = "en",
        });
        using var startDoc = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        var executionId = startDoc.RootElement.GetProperty("id").GetString();

        // Still queued (Pending) — the AI service has not picked it up in
        // tests, so pause is not a legal transition yet.
        var pause = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/executions/{executionId}/pause", new { });
        Assert.Equal(HttpStatusCode.Conflict, pause.StatusCode);
    }

    [Fact]
    public async Task CrossTenant_AgentsList_Returns403()
    {
        using var client = _factory.CreateClient();
        var orgA = await CreateOrgAsync(client, "p4-xa");
        var orgB = await CreateOrgAsync(client, "p4-xb");

        using var authed = AuthenticatedClient(orgA.AccessToken);
        var response = await authed.GetAsync($"/api/v1/organizations/{orgB.OrganizationId}/agents");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Approval_Decide_Approve_ThenAlreadyDecided_AndMemberForbidden()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p4-approval");

        // Seed a waiting approval directly (the AI service is not running in tests).
        Guid executionId;
        Guid approvalId;
        using (var scope = _factory.Services.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
            executionId = Guid.NewGuid();
            approvalId = Guid.NewGuid();
            ctx.Executions.Add(new Execution
            {
                Id = executionId,
                OrganizationId = org.OrganizationId,
                TriggeredBy = org.OwnerId,
                Status = ExecutionStatuses.WaitingApproval,
                ClientRequestId = "exec-approval-1",
            });
            ctx.Approvals.Add(new Approval
            {
                Id = approvalId,
                OrganizationId = org.OrganizationId,
                ExecutionId = executionId,
                StepId = "supervisor-00000001",
                StepName = "send_email",
                AgentType = "supervisor",
                Title = "Send email",
                Summary = "The supervisor wants to send an email.",
                ProposedActionJson = "{\"tool\":\"email\"}",
                Status = ApprovalStatuses.Pending,
                ExpiresAt = DateTime.UtcNow.AddHours(24),
            });
            await ctx.SaveChangesAsync();
        }

        var (_, memberToken) = await SeedMemberAsync(org.OrganizationId, "p4-approval", "Member");

        // Member cannot decide (approvals.decide is Owner/Admin only).
        using (var memberClient = AuthenticatedClient(memberToken))
        {
            var forbidden = await memberClient.PostAsJsonAsync(
                $"/api/v1/organizations/{org.OrganizationId}/approvals/{approvalId}/decide",
                new { decision = "approve" });
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }

        // Owner approves.
        using var authed = AuthenticatedClient(org.AccessToken);
        var decide = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/approvals/{approvalId}/decide",
            new { decision = "approve" });
        Assert.Equal(HttpStatusCode.OK, decide.StatusCode);
        using var decideDoc = JsonDocument.Parse(await decide.Content.ReadAsStringAsync());
        Assert.Equal("approved", decideDoc.RootElement.GetProperty("status").GetString());

        // Second decision on the same approval: 409.
        var again = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/approvals/{approvalId}/decide",
            new { decision = "reject", comment = "Too late." });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("conflict", await ErrorCodeAsync(again));

        // The execution is back to running.
        var get = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/executions/{executionId}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        using var getDoc = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
        Assert.Equal("running", getDoc.RootElement.GetProperty("status").GetString());
    }
}
