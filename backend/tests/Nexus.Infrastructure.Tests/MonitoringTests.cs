using Xunit;
using Microsoft.EntityFrameworkCore;
using Nexus.Application.Common.Models;
using Nexus.Application.Monitoring.Queries;
using Nexus.Domain.Agents;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Monitoring;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Tests;

/// <summary>
/// Phase 8: Monitoring queries (§14) — overview counts, audit-log
/// list/get with tenant scoping, execution/agent stats. The audit-log
/// query filter is also proven at the repository level (a second org's
/// rows are invisible even when the handler is bypassed).
/// </summary>
public sealed class MonitoringTests
{
    private readonly string _dbName = "Monitoring_" + Guid.NewGuid().ToString("N");

    private async Task<TestDb.SeededOrg> SeedOrgAsync()
    {
        await using var seedCtx = TestDb.Create(null, _dbName);
        await TestDb.SeedPermissionsAsync(seedCtx);
        var hasher = new PasswordHasherService();
        return await TestDb.SeedOrgAsync(seedCtx, "Org A", "org-a", "owner-a@example.com", hasher);
    }

    private async Task SeedMonitoringDataAsync(TestDb.SeededOrg org)
    {
        var orgId = org.Organization.Id;
        var ownerId = org.Owner.Id;
        await using var ctx = TestDb.Create(null, _dbName);

        var agent = new Agent
        {
            OrganizationId = orgId, AgentType = AgentTypes.Research, Name = "Research", Status = AgentStatuses.Active,
        };
        ctx.Agents.Add(agent);

        ctx.Executions.AddRange(
            new Execution
            {
                OrganizationId = orgId, TriggeredBy = ownerId, Status = ExecutionStatuses.Completed,
                CreatedAt = new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc),
                StartedAt = new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc),
                CompletedAt = new DateTime(2026, 11, 2, 10, 2, 0, DateTimeKind.Utc),
                TotalPromptTokens = 100, TotalCompletionTokens = 50, TotalTokens = 150,
                CurrentAgentId = agent.Id, CurrentAgentType = AgentTypes.Research,
            },
            new Execution
            {
                OrganizationId = orgId, TriggeredBy = ownerId, Status = ExecutionStatuses.Failed,
                CreatedAt = new DateTime(2026, 11, 9, 10, 0, 0, DateTimeKind.Utc),
                StartedAt = new DateTime(2026, 11, 9, 10, 0, 0, DateTimeKind.Utc),
                CompletedAt = new DateTime(2026, 11, 9, 10, 1, 0, DateTimeKind.Utc),
                TotalPromptTokens = 200, TotalCompletionTokens = 0, TotalTokens = 200,
                CurrentAgentId = agent.Id, CurrentAgentType = AgentTypes.Research,
                ErrorCode = "tool_failed",
            },
            new Execution
            {
                OrganizationId = orgId, TriggeredBy = ownerId, Status = ExecutionStatuses.Completed,
                CreatedAt = new DateTime(2026, 11, 9, 11, 0, 0, DateTimeKind.Utc),
                TotalPromptTokens = 10, TotalCompletionTokens = 0, TotalTokens = 10,
                CurrentAgentType = AgentTypes.Supervisor,
            });
        ctx.Approvals.AddRange(
            new Approval
            {
                OrganizationId = orgId, ExecutionId = Guid.NewGuid(), Status = ApprovalStatuses.Approved,
                Title = "a", Summary = "a", ExpiresAt = DateTime.UtcNow.AddHours(1),
                CreatedAt = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
                DecidedAt = new DateTime(2026, 11, 3, 1, 0, 0, DateTimeKind.Utc),
            },
            new Approval
            {
                OrganizationId = orgId, ExecutionId = Guid.NewGuid(), Status = ApprovalStatuses.Pending,
                Title = "b", Summary = "b", ExpiresAt = DateTime.UtcNow.AddHours(1),
                CreatedAt = new DateTime(2026, 11, 4, 0, 0, 0, DateTimeKind.Utc),
            },
            new Approval
            {
                OrganizationId = orgId, ExecutionId = Guid.NewGuid(), Status = ApprovalStatuses.Expired,
                Title = "c", Summary = "c", ExpiresAt = DateTime.UtcNow.AddHours(-1),
                CreatedAt = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc),
            });

        var docReady = new KnowledgeDocument
        {
            OrganizationId = orgId, Title = "Handbook", OriginalFileName = "handbook.pdf",
            FileType = "pdf", FileSizeBytes = 100, StoragePath = "x", Language = "ar",
            Version = 1, LogicalDocumentKey = "handbook", Status = KnowledgeDocumentStatuses.Ready,
            UploadedBy = ownerId, CreatedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var docFailed = new KnowledgeDocument
        {
            OrganizationId = orgId, Title = "Broken", OriginalFileName = "broken.pdf",
            FileType = "pdf", FileSizeBytes = 100, StoragePath = "y", Language = "ar",
            Version = 1, LogicalDocumentKey = "broken", Status = KnowledgeDocumentStatuses.Failed,
            UploadedBy = ownerId, CreatedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        ctx.KnowledgeDocuments.AddRange(docReady, docFailed);
        ctx.KnowledgeChunks.AddRange(
            new KnowledgeChunk { OrganizationId = orgId, DocumentId = docReady.Id, ChunkIndex = 0, ChunkText = "a", TokenCount = 10, DocumentVersion = 1 },
            new KnowledgeChunk { OrganizationId = orgId, DocumentId = docReady.Id, ChunkIndex = 1, ChunkText = "b", TokenCount = 10, DocumentVersion = 1 },
            new KnowledgeChunk { OrganizationId = orgId, DocumentId = docFailed.Id, ChunkIndex = 0, ChunkText = "c", TokenCount = 10, DocumentVersion = 1 });

        await ctx.SaveChangesAsync();
    }

    private async Task<Guid> SeedAuditRowsAsync(TestDb.SeededOrg orgA, TestDb.SeededOrg? orgB)
    {
        await using var ctx = TestDb.Create(null, _dbName);
        var first = new AuditLog
        {
            OrganizationId = orgA.Organization.Id, UserId = orgA.Owner.Id,
            EventType = "auth.login", EntityType = "User", EntityId = orgA.Owner.Id,
            DetailsJson = "{\"ip\":\"127.0.0.1\"}",
            CreatedAt = new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc),
        };
        ctx.AuditLogs.Add(first);
        ctx.AuditLogs.Add(new AuditLog
        {
            OrganizationId = orgA.Organization.Id, UserId = orgA.Owner.Id,
            EventType = "approval.approved", EntityType = "Approval", EntityId = Guid.NewGuid(),
            DetailsJson = "{\"decision\":\"approve\"}",
            CreatedAt = new DateTime(2026, 11, 10, 10, 0, 0, DateTimeKind.Utc),
        });
        if (orgB is not null)
        {
            ctx.AuditLogs.Add(new AuditLog
            {
                OrganizationId = orgB.Organization.Id, UserId = orgB.Owner.Id,
                EventType = "auth.login", EntityType = "User", EntityId = orgB.Owner.Id,
                CreatedAt = new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc),
            });
        }

        await ctx.SaveChangesAsync();
        return first.Id;
    }

    [Fact]
    public async Task Overview_CountsExecutionsApprovalsKnowledgeAgents_FromSameSources()
    {
        var org = await SeedOrgAsync();
        await SeedMonitoringDataAsync(org);

        await using var ctx = TestDb.Create(org.Organization.Id, _dbName);
        var handler = new GetMonitoringOverviewQueryHandler(
            new EfRepository<Execution>(ctx),
            new EfRepository<Approval>(ctx),
            new EfRepository<KnowledgeDocument>(ctx),
            new EfRepository<KnowledgeChunk>(ctx),
            new EfRepository<Agent>(ctx));

        var result = await handler.Handle(
            new GetMonitoringOverviewQuery(
                org.Organization.Id,
                new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 11, 30, 23, 59, 59, DateTimeKind.Utc)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var overview = result.Value!;
        Assert.Equal(3, overview.Executions.Total);
        Assert.Equal(2, overview.Executions.Completed);
        Assert.Equal(1, overview.Executions.Failed);
        Assert.Equal(0, overview.Executions.Cancelled);
        Assert.Equal(0, overview.Executions.Running);
        Assert.Equal(310, overview.TokenUsage.PromptTokens);
        Assert.Equal(50, overview.TokenUsage.CompletionTokens);
        Assert.Equal(360, overview.TokenUsage.TotalTokens);
        Assert.Equal(0m, overview.CostEstimate.Amount);
        Assert.Equal("USD", overview.CostEstimate.Currency);
        Assert.Equal("local-compute", overview.CostEstimate.Basis);
        Assert.Equal(1, overview.Approvals.Pending);
        Assert.Equal(1, overview.Approvals.Approved);
        Assert.Equal(0, overview.Approvals.Rejected);
        Assert.Equal(1, overview.Approvals.Expired);
        Assert.Equal(2, overview.Knowledge.Documents);
        Assert.Equal(1, overview.Knowledge.Indexed);
        Assert.Equal(1, overview.Knowledge.Failed);
        Assert.Equal(3, overview.Knowledge.Chunks);
        Assert.Equal(1, overview.Agents.Active);
    }

    [Fact]
    public async Task AuditLog_ListReturnsOnlyOwnOrgRows_AndFiltersByAction()
    {
        var orgA = await SeedOrgAsync();
        TestDb.SeededOrg orgB;
        await using (var seedCtx = TestDb.Create(null, _dbName))
        {
            await TestDb.SeedPermissionsAsync(seedCtx);
            orgB = await TestDb.SeedOrgAsync(seedCtx, "Org B", "org-b", "owner-b@example.com", new PasswordHasherService());
        }

        await SeedAuditRowsAsync(orgA, orgB);

        await using var ctx = TestDb.Create(orgA.Organization.Id, _dbName);
        var handler = new ListAuditLogQueryHandler(new EfRepository<AuditLog>(ctx));

        var all = await handler.Handle(
            new ListAuditLogQuery(orgA.Organization.Id, new PaginationRequest(1, 20), null, null, null, null, null, null),
            CancellationToken.None);
        Assert.True(all.IsSuccess);
        Assert.Equal(2, all.Value!.TotalItems);
        Assert.All(all.Value.Items, item => Assert.Equal(orgA.Organization.Id, item.OrganizationId));
        // Default sort is createdAt:desc — the approval row is newest.
        Assert.Equal("approval.approved", all.Value.Items[0].Action);
        Assert.Equal("user", all.Value.Items[0].ActorType);
        Assert.Equal("approve", all.Value.Items[0].Details!.Value.GetProperty("decision").GetString());

        var filtered = await handler.Handle(
            new ListAuditLogQuery(orgA.Organization.Id, new PaginationRequest(1, 20), null, "auth.login", null, null, null, null),
            CancellationToken.None);
        Assert.Equal(1, filtered.Value!.TotalItems);
        Assert.Equal("auth.login", filtered.Value.Items[0].Action);
    }

    [Fact]
    public async Task AuditLog_GetReturns404ForOtherOrgEntry()
    {
        var orgA = await SeedOrgAsync();
        TestDb.SeededOrg orgB;
        await using (var seedCtx = TestDb.Create(null, _dbName))
        {
            await TestDb.SeedPermissionsAsync(seedCtx);
            orgB = await TestDb.SeedOrgAsync(seedCtx, "Org B", "org-b", "owner-b@example.com", new PasswordHasherService());
        }

        var firstA = await SeedAuditRowsAsync(orgA, orgB);

        await using var ctxB = TestDb.Create(orgB.Organization.Id, _dbName);
        var handler = new GetAuditLogEntryQueryHandler(new EfRepository<AuditLog>(ctxB));
        var crossOrg = await handler.Handle(
            new GetAuditLogEntryQuery(orgB.Organization.Id, firstA), CancellationToken.None);
        Assert.False(crossOrg.IsSuccess);
        Assert.Equal("not_found", crossOrg.ErrorCode);

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        var ownHandler = new GetAuditLogEntryQueryHandler(new EfRepository<AuditLog>(ctxA));
        var own = await ownHandler.Handle(
            new GetAuditLogEntryQuery(orgA.Organization.Id, firstA), CancellationToken.None);
        Assert.True(own.IsSuccess);
        Assert.Equal("auth.login", own.Value!.Action);
    }

    [Fact]
    public async Task AuditLog_RepositoryFilterHidesOtherOrgRows_AndNullOrgRows()
    {
        var orgA = await SeedOrgAsync();
        await using (var seedCtx = TestDb.Create(null, _dbName))
        {
            seedCtx.AuditLogs.Add(new AuditLog
            {
                OrganizationId = null, UserId = null, EventType = "retention.purge",
                CreatedAt = DateTime.UtcNow,
            });
            await seedCtx.SaveChangesAsync();
        }

        await SeedAuditRowsAsync(orgA, null);

        // Under org A's tenant only org A's rows are visible; the platform
        // (null-org) retention row is hidden by the same filter.
        await using var ctx = TestDb.Create(orgA.Organization.Id, _dbName);
        var repo = new EfRepository<AuditLog>(ctx);
        var page = await repo.ListAsync(null, 1, 100);
        Assert.Equal(2, page.TotalItems);
        Assert.All(page.Items, item => Assert.Equal(orgA.Organization.Id, item.OrganizationId));

        // The filter — not the seed data — enforces it: unfiltered, all 3 rows exist.
        var unfiltered = await repo.ListUnfilteredAsync(null, 1, 100);
        Assert.Equal(3, unfiltered.TotalItems);
    }

    [Fact]
    public async Task ExecutionStats_GroupsByDay_AndByAgentType()
    {
        var org = await SeedOrgAsync();
        await SeedMonitoringDataAsync(org);

        await using var ctx = TestDb.Create(org.Organization.Id, _dbName);
        var handler = new GetExecutionStatsQueryHandler(new EfRepository<Execution>(ctx));
        var from = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 11, 30, 23, 59, 59, DateTimeKind.Utc);

        var byDay = await handler.Handle(
            new GetExecutionStatsQuery(org.Organization.Id, from, to, "day"), CancellationToken.None);
        Assert.True(byDay.IsSuccess);
        Assert.Equal(2, byDay.Value!.Points.Count);
        var nov2 = byDay.Value.Points.Single(p => p.Key == "2026-11-02");
        Assert.Equal(1, nov2.Executions);
        Assert.Equal(1, nov2.Completed);
        Assert.Equal(150, nov2.TotalTokens);
        Assert.Equal(120, nov2.AverageDurationSeconds);
        var nov9 = byDay.Value.Points.Single(p => p.Key == "2026-11-09");
        Assert.Equal(2, nov9.Executions);
        Assert.Equal(1, nov9.Completed);
        Assert.Equal(1, nov9.Failed);

        var byAgent = await handler.Handle(
            new GetExecutionStatsQuery(org.Organization.Id, from, to, "agentType"), CancellationToken.None);
        Assert.Equal(2, byAgent.Value!.Points.Count);
        Assert.Equal(2, byAgent.Value.Points.Single(p => p.Key == "research").Executions);
        Assert.Equal(1, byAgent.Value.Points.Single(p => p.Key == "supervisor").Executions);
    }

    [Fact]
    public async Task AgentStats_AttributesExecutionsToTheirAgent()
    {
        var org = await SeedOrgAsync();
        await SeedMonitoringDataAsync(org);

        await using var ctx = TestDb.Create(org.Organization.Id, _dbName);
        var handler = new GetAgentStatsQueryHandler(
            new EfRepository<Execution>(ctx), new EfRepository<Agent>(ctx));

        var result = await handler.Handle(
            new GetAgentStatsQuery(
                org.Organization.Id,
                new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 11, 30, 23, 59, 59, DateTimeKind.Utc)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        // Only the Research agent row exists; the Supervisor execution has
        // no agent row and is not attributed to anyone.
        var research = Assert.Single(result.Value!.Agents);
        Assert.Equal("research", research.AgentType);
        Assert.Equal(2, research.Executions);
        Assert.Equal(1, research.Completed);
        Assert.Equal(1, research.Failed);
        Assert.Equal(350, research.TotalTokens);
        Assert.Equal(120, research.AverageDurationSeconds);
    }
}
