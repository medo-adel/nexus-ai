using Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;
using Nexus.Domain.Identity;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Memory;
using Nexus.Domain.Monitoring;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Persistence;
using Nexus.Infrastructure.Retention;

namespace Nexus.Infrastructure.Tests;

/// <summary>
/// Phase 8: retention purge (docs/database/02-entities.md §4).
/// The purge is the ONLY place that hard-deletes rows, it is disabled +
/// dry-run by default in production config, and every rule is proven
/// here: dry-run deletes nothing, a real run deletes exactly the expired
/// rows, and a failed Qdrant delete keeps the SQL rows for retry.
/// </summary>
public sealed class RetentionPurgeTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly string _dbName = "Retention_" + Guid.NewGuid().ToString("N");

    private async Task<TestDb.SeededOrg> SeedOrgAsync(string slug = "org-a")
    {
        await using var seedCtx = TestDb.Create(null, _dbName);
        await TestDb.SeedPermissionsAsync(seedCtx);
        var hasher = new PasswordHasherService();
        return await TestDb.SeedOrgAsync(seedCtx, "Org " + slug, slug, $"owner-{slug}@example.com", hasher);
    }

    private async Task SeedExpiredRowsAsync(TestDb.SeededOrg org)
    {
        var orgId = org.Organization.Id;
        await using var ctx = TestDb.Create(null, _dbName);

        ctx.RefreshTokens.Add(new RefreshToken
        {
            UserId = org.Owner.Id, TokenHash = "expired-token-hash",
            ExpiresAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        });
        ctx.RefreshTokens.Add(new RefreshToken
        {
            UserId = org.Owner.Id, TokenHash = "live-token-hash",
            ExpiresAt = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        });

        var execution = new Execution
        {
            OrganizationId = orgId, TriggeredBy = org.Owner.Id, Status = ExecutionStatuses.Completed,
            CreatedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            CompletedAt = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc),
        };
        ctx.Executions.Add(execution);
        ctx.ExecutionSteps.Add(new ExecutionStep
        {
            OrganizationId = orgId, ExecutionId = execution.Id, StepKey = "research-1",
            StepOrder = 1, Status = ExecutionStepStatuses.Completed,
        });

        var approval = new Approval
        {
            OrganizationId = orgId, ExecutionId = execution.Id, Status = ApprovalStatuses.Approved,
            Title = "old", Summary = "old", ExpiresAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            CreatedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            DecidedAt = new DateTime(2024, 1, 1, 1, 0, 0, DateTimeKind.Utc),
        };
        ctx.Approvals.Add(approval);
        ctx.ApprovalHistory.Add(new ApprovalHistory
        {
            OrganizationId = orgId, ApprovalId = approval.Id, Action = "Approved",
            CreatedAt = new DateTime(2024, 1, 1, 1, 0, 0, DateTimeKind.Utc),
        });

        ctx.AuditLogs.Add(new AuditLog
        {
            OrganizationId = orgId, UserId = org.Owner.Id, EventType = "auth.login",
            CreatedAt = new DateTime(2023, 6, 1, 0, 0, 0, DateTimeKind.Utc),
        });

        ctx.Memories.Add(new Memory
        {
            OrganizationId = orgId, MemoryType = MemoryTypes.Conversation, Scope = MemoryScopes.Organization,
            ContentText = "old conversation memory",
            CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            LastAccessedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        });

        ctx.Tasks.Add(new Nexus.Domain.Workflows.Task
        {
            OrganizationId = orgId, Title = "old task", Status = Nexus.Domain.Workflows.TaskStatuses.Completed,
            CreatedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            CompletedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        });

        var v1 = new KnowledgeDocument
        {
            OrganizationId = orgId, Title = "Handbook", OriginalFileName = "handbook.pdf",
            FileType = "pdf", FileSizeBytes = 10, StoragePath = "v1", Language = "ar",
            Version = 1, LogicalDocumentKey = "handbook", Status = KnowledgeDocumentStatuses.Ready,
            UploadedBy = org.Owner.Id, CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var v2 = new KnowledgeDocument
        {
            OrganizationId = orgId, Title = "Handbook", OriginalFileName = "handbook.pdf",
            FileType = "pdf", FileSizeBytes = 12, StoragePath = "v2", Language = "ar",
            Version = 2, PreviousVersionId = v1.Id, LogicalDocumentKey = "handbook",
            Status = KnowledgeDocumentStatuses.Ready,
            UploadedBy = org.Owner.Id, CreatedAt = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
        };
        ctx.KnowledgeDocuments.AddRange(v1, v2);
        ctx.KnowledgeChunks.AddRange(
            new KnowledgeChunk { OrganizationId = orgId, DocumentId = v1.Id, ChunkIndex = 0, ChunkText = "old", TokenCount = 5, DocumentVersion = 1 },
            new KnowledgeChunk { OrganizationId = orgId, DocumentId = v2.Id, ChunkIndex = 0, ChunkText = "new", TokenCount = 5, DocumentVersion = 2 });

        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task DryRun_CountsExpiredRows_ButDeletesNothing()
    {
        var org = await SeedOrgAsync();
        await SeedExpiredRowsAsync(org);

        await using var ctx = TestDb.Create(null, _dbName);
        var result = await RetentionPurge.RunAsync(
            ctx, Now, dryRun: true, NullLogger.Instance,
            deleteQdrantPoints: (_, _, _, _) => Task.FromResult(true),
            CancellationToken.None);

        Assert.True(result.Deleted["refresh_tokens"] >= 1);
        Assert.True(result.Deleted["executions"] >= 1);
        Assert.True(result.Deleted["approvals"] >= 1);
        Assert.True(result.Deleted["audit_logs"] >= 1);
        Assert.True(result.Deleted["memories"] >= 1);
        Assert.True(result.Deleted["tasks"] >= 1);
        Assert.True(result.Deleted["knowledge_documents"] >= 1);

        // Nothing was actually removed.
        Assert.Equal(2, await ctx.RefreshTokens.IgnoreQueryFilters().CountAsync());
        Assert.Equal(1, await ctx.Executions.IgnoreQueryFilters().CountAsync());
        Assert.Equal(2, await ctx.KnowledgeDocuments.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task RealRun_DeletesExpiredRows_AndKeepsLiveOnes()
    {
        var org = await SeedOrgAsync();
        await SeedExpiredRowsAsync(org);

        await using var ctx = TestDb.Create(null, _dbName);
        var result = await RetentionPurge.RunAsync(
            ctx, Now, dryRun: false, NullLogger.Instance,
            deleteQdrantPoints: (_, _, _, _) => Task.FromResult(true),
            CancellationToken.None);

        Assert.Equal(1, result.Deleted["refresh_tokens"]); // the live token survives
        Assert.Equal(1, result.Deleted["executions"]);
        Assert.Equal(1, result.Deleted["execution_steps"]);
        Assert.Equal(1, result.Deleted["approvals"]);
        Assert.Equal(1, result.Deleted["approval_history"]);
        Assert.Equal(1, result.Deleted["audit_logs"]);
        Assert.Equal(1, result.Deleted["memories"]);
        Assert.Equal(1, result.Deleted["tasks"]);
        Assert.Equal(1, result.Deleted["knowledge_documents"]); // v1 only; v2 survives
        Assert.Equal(1, result.Deleted["knowledge_chunks"]);

        Assert.Single(await ctx.RefreshTokens.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await ctx.Executions.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await ctx.ExecutionSteps.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await ctx.Approvals.IgnoreQueryFilters().ToListAsync());
        Assert.Single(await ctx.KnowledgeDocuments.IgnoreQueryFilters().ToListAsync());
        Assert.Single(await ctx.KnowledgeChunks.IgnoreQueryFilters().ToListAsync());

        // The purge writes one summary audit row (after the audit-log purge).
        var summary = await ctx.AuditLogs.IgnoreQueryFilters()
            .FirstOrDefaultAsync(a => a.EventType == "retention.purge");
        Assert.NotNull(summary);
        Assert.Null(summary.OrganizationId);
        Assert.Contains("executions", summary.DetailsJson ?? string.Empty);
    }

    [Fact]
    public async Task QdrantFailure_KeepsSqlRows_ForRetry()
    {
        var org = await SeedOrgAsync();
        await SeedExpiredRowsAsync(org);

        await using var ctx = TestDb.Create(null, _dbName);
        var result = await RetentionPurge.RunAsync(
            ctx, Now, dryRun: false, NullLogger.Instance,
            deleteQdrantPoints: (_, _, _, _) => Task.FromResult(false),
            CancellationToken.None);

        Assert.Equal(1, result.QdrantFailures);
        Assert.False(result.Deleted.ContainsKey("knowledge_documents"));
        // v1 + its chunk survive so the next run can retry the Qdrant delete.
        Assert.Equal(2, await ctx.KnowledgeDocuments.IgnoreQueryFilters().CountAsync());
        Assert.Equal(2, await ctx.KnowledgeChunks.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task SoftDeletedOrg_OlderThan90Days_IsHardDeleted_WithChildren()
    {
        var org = await SeedOrgAsync("org-old");
        var keeper = await SeedOrgAsync("org-keeper");
        await using (var ctx = TestDb.Create(null, _dbName))
        {
            var oldOrg = await ctx.Organizations.IgnoreQueryFilters()
                .FirstAsync(o => o.Id == org.Organization.Id);
            oldOrg.IsDeleted = true;
            oldOrg.DeletedAt = Now.AddDays(-100);
            ctx.Agents.Add(new Agent
            {
                OrganizationId = oldOrg.Id, AgentType = AgentTypes.Research,
                Name = "Research", Status = AgentStatuses.Active,
            });
            await ctx.SaveChangesAsync();
        }

        await using var ctx = TestDb.Create(null, _dbName);
        var result = await RetentionPurge.RunAsync(
            ctx, Now, dryRun: false, NullLogger.Instance,
            deleteQdrantPoints: (_, _, _, _) => Task.FromResult(true),
            CancellationToken.None);

        Assert.Equal(1, result.Deleted["organizations"]);
        Assert.Equal(1, result.Deleted["agents"]);
        Assert.Null(await ctx.Organizations.IgnoreQueryFilters()
            .FirstOrDefaultAsync(o => o.Id == org.Organization.Id));
        // The other org is untouched.
        Assert.NotNull(await ctx.Organizations.IgnoreQueryFilters()
            .FirstOrDefaultAsync(o => o.Id == keeper.Organization.Id));
    }

    [Fact]
    public async Task User_WithOnlyRemovedMembership_IsAnonymised_NotDeleted()
    {
        var org = await SeedOrgAsync();
        var hasher = new PasswordHasherService();
        User leaver;
        await using (var ctx = TestDb.Create(null, _dbName))
        {
            leaver = await TestDb.SeedMemberAsync(ctx, org, "leaver@example.com", Domain.Authorization.RoleNames.Member, hasher);
            var membership = await ctx.OrganizationMemberships.IgnoreQueryFilters()
                .FirstAsync(m => m.UserId == leaver.Id);
            membership.Status = "Removed";
            membership.IsDeleted = true;
            membership.DeletedAt = Now.AddDays(-40);
            await ctx.SaveChangesAsync();
        }

        await using var ctx = TestDb.Create(null, _dbName);
        var result = await RetentionPurge.RunAsync(
            ctx, Now, dryRun: false, NullLogger.Instance,
            deleteQdrantPoints: (_, _, _, _) => Task.FromResult(true),
            CancellationToken.None);

        Assert.Equal(1, result.Deleted["users_anonymised"]);
        var anonymised = await ctx.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == leaver.Id);
        Assert.StartsWith("anonymised-", anonymised.Email);
        Assert.Equal("Anonymised user", anonymised.FullName);
        Assert.False(anonymised.IsActive);

        // The org owner (active membership) is untouched.
        var owner = await ctx.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == org.Owner.Id);
        Assert.Equal("owner-org-a@example.com", owner.Email);
    }
}
