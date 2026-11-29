using Xunit;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Nexus.Security.Tests;

/// <summary>
/// Phase 6 API tests: workflow definition CRUD/versioning/execute and
/// tasks over the real API (in-memory DB) — auth, permissions,
/// cross-tenant 403, and the 202 execute + idempotency replay.
/// </summary>
public sealed class WorkflowApiTests : IClassFixture<NexusApiFactory>
{
    private readonly NexusApiFactory _factory;

    public WorkflowApiTests(NexusApiFactory factory)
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

    private HttpClient AuthenticatedClient(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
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

    private static object WorkflowBody(string name = "Weekly report") => new
    {
        name,
        description = "Research, draft, review.",
        status = "active",
        mode = "sequential",
        steps = new[]
        {
            new
            {
                id = "step-1",
                name = "Research topic",
                agentId = (Guid?)null,
                agentType = "research",
                dependsOn = Array.Empty<string>(),
                input = new { topic = "{{input.topic}}" },
                requiresApproval = false,
                requiresTwoApprovals = false,
                approvalKind = "standard",
                timeoutSeconds = 300,
                maxRetries = 2,
            },
            new
            {
                id = "step-2",
                name = "Draft report",
                agentId = (Guid?)null,
                agentType = "documentation",
                dependsOn = new[] { "step-1" },
                input = new { research = "{{step-1.output}}" },
                requiresApproval = false,
                requiresTwoApprovals = false,
                approvalKind = "standard",
                timeoutSeconds = 300,
                maxRetries = 2,
            },
        },
        limits = new { maxExecutionTimeSeconds = 3600, maxIterations = 50 },
        onApprovalExpired = "Cancel",
        requiresApproval = false,
    };

    [Fact]
    public async Task Unauthenticated_Workflows_And_Tasks_Return401()
    {
        using var client = _factory.CreateClient();
        var orgId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.GetAsync($"/api/v1/organizations/{orgId}/workflows")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.GetAsync($"/api/v1/organizations/{orgId}/tasks")).StatusCode);
    }

    [Fact]
    public async Task Workflow_Create_Get_Execute_Returns201_200_202_AndReplay()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p6-wf");

        using var authed = AuthenticatedClient(org.AccessToken);
        var create = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/workflows", WorkflowBody());
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createDoc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var workflowId = createDoc.RootElement.GetProperty("id").GetString()!;
        Assert.Equal(1, createDoc.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("active", createDoc.RootElement.GetProperty("status").GetString());
        // Agent ids were resolved from the seeded agents.
        Assert.NotNull(createDoc.RootElement.GetProperty("steps")[0].GetProperty("agentId").GetString());

        var get = await authed.GetAsync($"/api/v1/organizations/{org.OrganizationId}/workflows/{workflowId}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);

        var executeRequest = new HttpRequestMessage(HttpMethod.Post,
            $"/api/v1/organizations/{org.OrganizationId}/workflows/{workflowId}/execute")
        {
            Content = JsonContent.Create(new { input = new { topic = "Q4 sales" }, priority = "normal" }),
        };
        executeRequest.Headers.Add("Idempotency-Key", "wf-exec-1");
        var execute = await authed.SendAsync(executeRequest);
        Assert.Equal(HttpStatusCode.Accepted, execute.StatusCode);
        using var executeDoc = JsonDocument.Parse(await execute.Content.ReadAsStringAsync());
        Assert.Equal(workflowId, executeDoc.RootElement.GetProperty("workflowId").GetString());
        Assert.Equal(1, executeDoc.RootElement.GetProperty("workflowVersion").GetInt32());
        Assert.Equal("queued", executeDoc.RootElement.GetProperty("status").GetString());
        var executionId = executeDoc.RootElement.GetProperty("id").GetString()!;

        // Same key + same body replays the same execution.
        var replayRequest = new HttpRequestMessage(HttpMethod.Post,
            $"/api/v1/organizations/{org.OrganizationId}/workflows/{workflowId}/execute")
        {
            Content = JsonContent.Create(new { input = new { topic = "Q4 sales" }, priority = "normal" }),
        };
        replayRequest.Headers.Add("Idempotency-Key", "wf-exec-1");
        var replay = await authed.SendAsync(replayRequest);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        using var replayDoc = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
        Assert.Equal(executionId, replayDoc.RootElement.GetProperty("id").GetString());

        // The execution is visible via GET.
        var getExecution = await authed.GetAsync(
            $"/api/v1/organizations/{org.OrganizationId}/executions/{executionId}");
        Assert.Equal(HttpStatusCode.OK, getExecution.StatusCode);
    }

    [Fact]
    public async Task Workflow_Create_WithCycle_Returns422()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p6-cycle");

        using var authed = AuthenticatedClient(org.AccessToken);
        var cyclic = new
        {
            name = "Cycle",
            description = (string?)null,
            status = "active",
            mode = "parallel",
            steps = new[]
            {
                new
                {
                    id = "step-1", name = "A", agentId = (Guid?)null, agentType = "research",
                    dependsOn = new[] { "step-2" }, input = (object?)null,
                    requiresApproval = false, requiresTwoApprovals = false,
                    approvalKind = "standard", timeoutSeconds = (int?)null, maxRetries = 0,
                },
                new
                {
                    id = "step-2", name = "B", agentId = (Guid?)null, agentType = "documentation",
                    dependsOn = new[] { "step-1" }, input = (object?)null,
                    requiresApproval = false, requiresTwoApprovals = false,
                    approvalKind = "standard", timeoutSeconds = (int?)null, maxRetries = 0,
                },
            },
            limits = new { maxExecutionTimeSeconds = 3600, maxIterations = 50 },
            onApprovalExpired = "Cancel",
            requiresApproval = false,
        };
        var response = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/workflows", cyclic);
        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Equal("unprocessable", await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Workflow_Put_CreatesNewVersion_AndDelete_AfterExecution_Conflicts()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p6-version");

        using var authed = AuthenticatedClient(org.AccessToken);
        var create = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/workflows", WorkflowBody());
        using var createDoc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var workflowId = createDoc.RootElement.GetProperty("id").GetString()!;

        var update = await authed.PutAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/workflows/{workflowId}", WorkflowBody());
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using var updateDoc = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
        Assert.Equal(2, updateDoc.RootElement.GetProperty("version").GetInt32());

        var getV1 = await authed.GetAsync(
            $"/api/v1/organizations/{org.OrganizationId}/workflows/{workflowId}?version=1");
        Assert.Equal(HttpStatusCode.OK, getV1.StatusCode);
        using var v1Doc = JsonDocument.Parse(await getV1.Content.ReadAsStringAsync());
        Assert.Equal(1, v1Doc.RootElement.GetProperty("version").GetInt32());

        var execute = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/workflows/{workflowId}/execute",
            new { input = new { topic = "Q4" }, priority = "normal" });
        Assert.Equal(HttpStatusCode.Accepted, execute.StatusCode);

        // The execution is still queued (running), so delete must 409.
        var delete = await authed.DeleteAsync(
            $"/api/v1/organizations/{org.OrganizationId}/workflows/{workflowId}");
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Equal("conflict", await ErrorCodeAsync(delete));
    }

    [Fact]
    public async Task CrossTenant_Workflows_Return403()
    {
        using var client = _factory.CreateClient();
        var orgA = await CreateOrgAsync(client, "p6-xa");
        var orgB = await CreateOrgAsync(client, "p6-xb");

        using var authed = AuthenticatedClient(orgA.AccessToken);
        var response = await authed.GetAsync($"/api/v1/organizations/{orgB.OrganizationId}/workflows");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Task_Create_Patch_Complete_AndAssign_NonMember_404()
    {
        using var client = _factory.CreateClient();
        var org = await CreateOrgAsync(client, "p6-task");

        using var authed = AuthenticatedClient(org.AccessToken);
        var create = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/tasks",
            new { title = "Review draft", description = "Please review.", priority = "high" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createDoc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var taskId = createDoc.RootElement.GetProperty("id").GetString()!;
        Assert.Equal("open", createDoc.RootElement.GetProperty("status").GetString());

        var complete = await authed.PatchAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/tasks/{taskId}",
            new { status = "completed" });
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        using var completeDoc = JsonDocument.Parse(await complete.Content.ReadAsStringAsync());
        Assert.Equal("completed", completeDoc.RootElement.GetProperty("status").GetString());
        Assert.NotNull(completeDoc.RootElement.GetProperty("completedAt").GetString());

        var assign = await authed.PostAsJsonAsync(
            $"/api/v1/organizations/{org.OrganizationId}/tasks/{taskId}/assign",
            new { assigneeId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, assign.StatusCode);
    }
}
