using Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Messaging;
using Nexus.Domain.Agents;
using Nexus.Infrastructure.Messaging;
using Nexus.Infrastructure.Persistence;
using Nexus.Infrastructure.Persistence.Seed;

namespace Nexus.Infrastructure.Tests;

/// <summary>Phase 4 infrastructure tests: tool/agent seeding, cross-org isolation, event application.</summary>
public sealed class Phase4InfrastructureTests
{
    [Fact]
    public async Task ToolSeed_SeedsThreeTools_Idempotently_WithDeterministicIds()
    {
        await using var context = TestDb.Create(null, nameof(ToolSeed_SeedsThreeTools_Idempotently_WithDeterministicIds));
        await ToolSeed.SeedAsync(context);
        await ToolSeed.SeedAsync(context); // second run must not duplicate

        var tools = await context.Tools.OrderBy(t => t.Code).ToListAsync();
        Assert.Equal(3, tools.Count);
        Assert.Equal(new[] { "database_readonly", "email", "web_search" }, tools.Select(t => t.Code).ToArray());
        Assert.Equal(ToolSeed.IdForCode("web_search"), tools.Single(t => t.Code == "web_search").Id);
    }

    [Fact]
    public async Task AgentSeeder_SeedsNineAgents_WithDefaultConfigs_AndExpectedToolGrants()
    {
        var orgId = Guid.NewGuid();
        await using var context = TestDb.Create(orgId, nameof(AgentSeeder_SeedsNineAgents_WithDefaultConfigs_AndExpectedToolGrants));
        await ToolSeed.SeedAsync(context);
        var seeder = new AgentSeeder(
            new EfRepository<Agent>(context),
            new EfRepository<AgentConfig>(context),
            new EfRepository<ToolPermission>(context),
            new EfRepository<Tool>(context));
        await seeder.SeedAgentsAsync(orgId, Guid.NewGuid());
        await context.SaveChangesAsync();

        var agents = await context.Agents.OrderBy(a => a.AgentType).ToListAsync();
        Assert.Equal(9, agents.Count);
        Assert.Equal(AgentTypes.All.OrderBy(t => t).ToArray(), agents.Select(a => a.AgentType).ToArray());
        Assert.All(agents, a => Assert.Equal(AgentStatuses.Active, a.Status));

        // Exactly one ACTIVE config per agent, version 1, default model.
        var configs = await context.AgentConfigs.ToListAsync();
        Assert.Equal(9, configs.Count);
        Assert.All(configs, c =>
        {
            Assert.True(c.IsActive);
            Assert.Equal(1, c.Version);
            Assert.Equal("qwen2.5-coder:7b", c.LlmModel);
            Assert.Equal("Ollama", c.LlmProvider);
            Assert.Equal(0.2m, c.Temperature);
        });
        Assert.All(agents, a => Assert.Contains(configs, c => c.Id == a.CurrentConfigId));

        // Tool grants: one row per (agent, tool) = 27 rows, matching the
        // Python allowed_tools_for_agent defaults (see AgentMapper).
        var grants = await context.ToolPermissions.ToListAsync();
        Assert.Equal(27, grants.Count);

        var supervisor = agents.Single(a => a.AgentType == AgentTypes.Supervisor);
        var supervisorTools = grants.Where(g => g.AgentId == supervisor.Id).Select(g => g.ToolId).ToHashSet();
        var toolByCode = await context.Tools.ToDictionaryAsync(t => t.Code, t => t.Id);
        Assert.Contains(toolByCode["email"], supervisorTools);

        var planning = agents.Single(a => a.AgentType == AgentTypes.Planning);
        var planningTools = grants.Where(g => g.AgentId == planning.Id).Select(g => g.ToolId).ToHashSet();
        Assert.DoesNotContain(toolByCode["email"], planningTools);
        Assert.DoesNotContain(toolByCode["web_search"], planningTools);
        Assert.Contains(toolByCode["database_readonly"], planningTools);

        // Idempotent: second seeding skips existing agent types.
        await seeder.SeedAgentsAsync(orgId, Guid.NewGuid());
        await context.SaveChangesAsync();
        Assert.Equal(9, await context.Agents.CountAsync());
    }

    [Fact]
    public async Task CrossOrgIsolation_AgentsExecutionsApprovals_AreInvisibleToOtherOrgs()
    {
        var orgA = Guid.NewGuid();
        var orgB = Guid.NewGuid();
        var dbName = nameof(CrossOrgIsolation_AgentsExecutionsApprovals_AreInvisibleToOtherOrgs);

        await using var contextA = TestDb.Create(orgA, dbName);
        await ToolSeed.SeedAsync(contextA);
        var seeder = new AgentSeeder(
            new EfRepository<Agent>(contextA),
            new EfRepository<AgentConfig>(contextA),
            new EfRepository<ToolPermission>(contextA),
            new EfRepository<Tool>(contextA));
        await seeder.SeedAgentsAsync(orgA, Guid.NewGuid());
        var execution = new Nexus.Domain.Executions.Execution
        {
            OrganizationId = orgA,
            TriggeredBy = Guid.NewGuid(),
            Status = Nexus.Domain.Executions.ExecutionStatuses.Running,
            ClientRequestId = "exec-1",
        };
        contextA.Executions.Add(execution);
        var approval = new Nexus.Domain.Approvals.Approval
        {
            OrganizationId = orgA,
            ExecutionId = execution.Id,
            StepName = "send_email",
            Title = "Send email",
            Status = Nexus.Domain.Approvals.ApprovalStatuses.Pending,
            ExpiresAt = DateTime.UtcNow.AddHours(24),
        };
        contextA.Approvals.Add(approval);
        await contextA.SaveChangesAsync();

        await using var contextB = TestDb.Create(orgB, dbName);
        Assert.Equal(0, await contextB.Agents.CountAsync());
        Assert.Equal(0, await contextB.Executions.CountAsync());
        Assert.Equal(0, await contextB.Approvals.CountAsync());

        // Unfiltered reads confirm the rows exist — the filter, not the data, hides them.
        Assert.Equal(9, await contextB.Agents.IgnoreQueryFilters().CountAsync());
        Assert.Equal(1, await contextB.Executions.IgnoreQueryFilters().CountAsync());
        Assert.Equal(1, await contextB.Approvals.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task ExecutionEventApplier_AppliesStepAndCompletionEvents()
    {
        var orgId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var dbName = nameof(ExecutionEventApplier_AppliesStepAndCompletionEvents);
        await using var context = TestDb.Create(orgId, dbName);

        var execution = new Nexus.Domain.Executions.Execution
        {
            Id = executionId,
            OrganizationId = orgId,
            TriggeredBy = Guid.NewGuid(),
            Status = Nexus.Domain.Executions.ExecutionStatuses.Pending,
            ClientRequestId = "exec-1",
        };
        context.Executions.Add(execution);
        await context.SaveChangesAsync();

        var applier = new ExecutionEventApplier(context, new NullRealtimeNotifier(), new TestLogger());

        var stepCompleted = MessagingEnvelope.BuildEvent("execution.step.completed", orgId, "ai-service", new
        {
            executionId = executionId.ToString(),
            stepId = "research-a1b2c3d4",
            agentType = "research",
            status = "completed",
            output = "Found 3 sources.",
            tokens = new { prompt = 10, completion = 20, total = 30 },
            durationMs = 1200,
            timestamp = DateTime.UtcNow.ToString("o"),
        });
        Assert.True(await applier.ApplyAsync(stepCompleted));

        var step = await context.ExecutionSteps.SingleAsync();
        Assert.Equal("research-a1b2c3d4", step.StepKey);
        Assert.Equal("research", step.AgentType);
        Assert.Equal(10, step.PromptTokens);
        Assert.Equal(20, step.CompletionTokens);

        var completed = MessagingEnvelope.BuildEvent("execution.completed", orgId, "ai-service", new
        {
            executionId = executionId.ToString(),
            status = "completed",
            output = "Report ready.",
            tokens = new { prompt = 100, completion = 200, total = 300 },
            timestamp = DateTime.UtcNow.ToString("o"),
        });
        Assert.True(await applier.ApplyAsync(completed));

        var reloaded = await context.Executions.SingleAsync();
        Assert.Equal(Nexus.Domain.Executions.ExecutionStatuses.Completed, reloaded.Status);
        Assert.Equal(300, reloaded.TotalTokens);

        // Idempotent re-application: the same completed event does not change anything.
        Assert.True(await applier.ApplyAsync(completed));
        Assert.Equal(1, await context.ExecutionSteps.CountAsync());
    }

    [Fact]
    public async Task ExecutionEventApplier_ApprovalRequested_CreatesApprovalAndWaits()
    {
        var orgId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var dbName = nameof(ExecutionEventApplier_ApprovalRequested_CreatesApprovalAndWaits);
        await using var context = TestDb.Create(orgId, dbName);

        var execution = new Nexus.Domain.Executions.Execution
        {
            Id = executionId,
            OrganizationId = orgId,
            TriggeredBy = Guid.NewGuid(),
            Status = Nexus.Domain.Executions.ExecutionStatuses.Running,
            ClientRequestId = "exec-1",
        };
        context.Executions.Add(execution);
        await context.SaveChangesAsync();

        var applier = new ExecutionEventApplier(context, new NullRealtimeNotifier(), new TestLogger());

        var approvalId = Guid.NewGuid();
        var requested = MessagingEnvelope.BuildEvent("approval.requested", orgId, "ai-service", new
        {
            executionId = executionId.ToString(),
            approvalId = approvalId.ToString(),
            stepId = "supervisor-00000001",
            stepName = "send_email",
            agentType = "supervisor",
            title = "Send email",
            summary = "The supervisor wants to send an email.",
            proposedAction = new { tool = "email" },
            requestedBy = "system",
            timestamp = DateTime.UtcNow.ToString("o"),
        });
        Assert.True(await applier.ApplyAsync(requested));

        var approval = await context.Approvals.SingleAsync();
        Assert.Equal(approvalId, approval.Id);
        Assert.Equal(Nexus.Domain.Approvals.ApprovalStatuses.Pending, approval.Status);
        Assert.Null(approval.RequestedByUserId); // "system" requester
        Assert.Equal(1, await context.ApprovalHistories.CountAsync());

        var reloaded = await context.Executions.SingleAsync();
        Assert.Equal(Nexus.Domain.Executions.ExecutionStatuses.WaitingApproval, reloaded.Status);

        // Duplicate delivery is a no-op (same eventId would also be deduped by the consumer).
        Assert.True(await applier.ApplyAsync(requested));
        Assert.Equal(1, await context.Approvals.CountAsync());
    }

    private sealed class NullRealtimeNotifier : IRealtimeNotifier
    {
        public Task ExecutionStatusChangedAsync(Guid organizationId, Guid executionId, string status, string? currentAgentType, CancellationToken ct = default) => Task.CompletedTask;
        public Task StepCompletedAsync(Guid organizationId, Guid executionId, object stepPayload, CancellationToken ct = default) => Task.CompletedTask;
        public Task StepFailedAsync(Guid organizationId, Guid executionId, object stepPayload, CancellationToken ct = default) => Task.CompletedTask;
        public Task ExecutionCompletedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task ExecutionFailedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApprovalRequestedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApprovalDecidedAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApprovalExpiredAsync(Guid organizationId, Guid executionId, object payload, CancellationToken ct = default) => Task.CompletedTask;
    }
}

    /// <summary>Minimal ILogger for tests — avoids a package dependency on the logging abstractions.</summary>
    private sealed class TestLogger : ILogger<ExecutionEventApplier>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => false;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
    }
