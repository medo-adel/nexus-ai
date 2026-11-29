using Xunit;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Memory;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Messaging;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Tests;

/// <summary>
/// Phase 5 tenant isolation (ADR-002): Org A cannot list/read Org B's
/// documents, chunks, memories, or conversations — enforced by the
/// global query filters, proven here against the real EfRepository.
/// Plus DocumentEventApplier behaviour (idempotent, org-scoped).
/// </summary>
public sealed class KnowledgeTenantIsolationTests
{
    private readonly string _dbName = "KnowledgeIsolation_" + Guid.NewGuid().ToString("N");

    private async Task<(TestDb.SeededOrg OrgA, TestDb.SeededOrg OrgB)> SeedTwoOrgsAsync()
    {
        await using var seedCtx = TestDb.Create(null, _dbName);
        await TestDb.SeedPermissionsAsync(seedCtx);
        var hasher = new PasswordHasherService();
        var orgA = await TestDb.SeedOrgAsync(seedCtx, "Org A", "org-a", "owner-a@example.com", hasher);
        var orgB = await TestDb.SeedOrgAsync(seedCtx, "Org B", "org-b", "owner-b@example.com", hasher);
        return (orgA, orgB);
    }

    private async Task<Guid> SeedDocumentAsync(Guid orgId, Guid userId, string key)
    {
        await using var ctx = TestDb.Create(null, _dbName);
        var document = new KnowledgeDocument
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            Title = "Handbook",
            OriginalFileName = "handbook.pdf",
            FileType = KnowledgeFileTypes.Pdf,
            FileSizeBytes = 100,
            StoragePath = "org/doc/v1/handbook.pdf",
            Language = "ar",
            Version = 1,
            LogicalDocumentKey = key,
            Status = KnowledgeDocumentStatuses.Ready,
            ChunkCount = 1,
            UploadedBy = userId,
        };
        ctx.KnowledgeDocuments.Add(document);
        ctx.KnowledgeChunks.Add(new KnowledgeChunk
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            DocumentId = document.Id,
            ChunkIndex = 0,
            ChunkText = "Annual leave is 21 days.",
            TokenCount = 10,
            OverlapTokens = 0,
            Language = "ar",
            DocumentVersion = 1,
            EmbeddingModel = "nomic-embed-text:latest",
            EmbeddingStatus = KnowledgeChunkEmbeddingStatuses.Embedded,
        });
        ctx.Memories.Add(new Memory
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            UserId = null,
            MemoryType = MemoryTypes.LongTerm,
            Scope = MemoryScopes.Organization,
            Title = "Policy",
            ContentText = "Leave is 21 days.",
        });
        var conversation = new Conversation
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            UserId = userId,
            Title = "Ask",
            Language = "ar",
        };
        ctx.Conversations.Add(conversation);
        ctx.ConversationMessages.Add(new ConversationMessage
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            ConversationId = conversation.Id,
            Role = "user",
            Content = "What is the leave policy?",
        });
        await ctx.SaveChangesAsync();
        return document.Id;
    }

    [Fact]
    public async Task FilteredList_ReturnsOnlyOwnOrgDocumentsChunksMemoriesConversations()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();
        var docA = await SeedDocumentAsync(orgA.Organization.Id, orgA.Owner.Id, "handbook-a");
        _ = await SeedDocumentAsync(orgB.Organization.Id, orgB.Owner.Id, "handbook-b");

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        Assert.Single((await new EfRepository<KnowledgeDocument>(ctxA).ListAsync(null, 1, 100)).Items);
        Assert.Single((await new EfRepository<KnowledgeChunk>(ctxA).ListAsync(null, 1, 100)).Items);
        Assert.Single((await new EfRepository<Memory>(ctxA).ListAsync(null, 1, 100)).Items);
        Assert.Single((await new EfRepository<Conversation>(ctxA).ListAsync(null, 1, 100)).Items);
        Assert.Single((await new EfRepository<ConversationMessage>(ctxA).ListAsync(null, 1, 100)).Items);

        // Org A cannot read Org B's document by id through the filtered repo.
        await using var ctxB = TestDb.Create(orgB.Organization.Id, _dbName);
        var docB = await new EfRepository<KnowledgeDocument>(ctxB).ListAsync(null, 1, 100);
        Assert.Single(docB.Items);
        Assert.NotEqual(docA, docB.Items[0].Id);

        var docAFromB = await new EfRepository<KnowledgeDocument>(ctxB).GetByIdAsync(docA);
        Assert.Null(docAFromB);
    }

    [Fact]
    public async Task FilterGuard_IgnoreQueryFiltersRevealsBothOrgsDocuments()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();
        _ = await SeedDocumentAsync(orgA.Organization.Id, orgA.Owner.Id, "handbook-a");
        _ = await SeedDocumentAsync(orgB.Organization.Id, orgB.Owner.Id, "handbook-b");

        await using var ctx = TestDb.Create(null, _dbName);
        var all = await ctx.KnowledgeDocuments.IgnoreQueryFilters().ToListAsync();
        Assert.Equal(2, all.Count);
    }

    // ---------- DocumentEventApplier ----------

    private sealed class StubAiService : IAiServiceClient
    {
        public List<int> DeletedVersions { get; } = new();

        public Task<bool> CancelExecutionAsync(Guid executionId, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> StartExecutionAsync(Guid executionId, Guid organizationId, Guid userId, string task,
            string language = "ar", string? inputJson = null, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> ResumeApprovalAsync(Guid executionId, Guid approvalId, string decision, string? comment,
            Guid? approverUserId = null, int? approvalsReceivedCount = null,
            CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> RetryFromCheckpointAsync(Guid executionId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<bool> ExpireApprovalAsync(Guid executionId, string outcome, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<AiServiceExecutionStatus?> GetExecutionStatusAsync(Guid executionId, CancellationToken ct = default) =>
            Task.FromResult<AiServiceExecutionStatus?>(null);

        public Task<bool> DeleteVersionPointsAsync(Guid organizationId, Guid documentId, int version, CancellationToken ct = default)
        {
            DeletedVersions.Add(version);
            return Task.FromResult(true);
        }
    }

    private sealed class NullNotifier : IRealtimeNotifier
    {
        public Task ExecutionStatusChangedAsync(Guid o, Guid e, string s, string? a, CancellationToken ct = default) => Task.CompletedTask;
        public Task StepCompletedAsync(Guid o, Guid e, object p, CancellationToken ct = default) => Task.CompletedTask;
        public Task StepFailedAsync(Guid o, Guid e, object p, CancellationToken ct = default) => Task.CompletedTask;
        public Task ExecutionCompletedAsync(Guid o, Guid e, object p, CancellationToken ct = default) => Task.CompletedTask;
        public Task ExecutionFailedAsync(Guid o, Guid e, object p, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApprovalRequestedAsync(Guid o, Guid e, object p, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApprovalDecidedAsync(Guid o, Guid e, object p, CancellationToken ct = default) => Task.CompletedTask;
        public Task ApprovalExpiredAsync(Guid o, Guid e, object p, CancellationToken ct = default) => Task.CompletedTask;
        public Task DocumentStatusChangedAsync(Guid o, Guid d, string s, object p, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static JsonElement Envelope(string eventType, Guid orgId, string dataJson)
    {
        var json = $"{{\"eventId\":\"{Guid.NewGuid()}\",\"eventType\":\"{eventType}\",\"organizationId\":\"{orgId}\",\"data\":{dataJson}}}";
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public async Task Applier_Completed_MarksReady_InsertsChunks_AndIsIdempotent()
    {
        var (orgA, _) = await SeedTwoOrgsAsync();
        var orgId = orgA.Organization.Id;
        await using var seedCtx = TestDb.Create(null, _dbName);
        var document = new KnowledgeDocument
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            Title = "H",
            OriginalFileName = "h.txt",
            FileType = KnowledgeFileTypes.Txt,
            FileSizeBytes = 50,
            StoragePath = "x",
            Language = "ar",
            Version = 1,
            LogicalDocumentKey = "h",
            Status = KnowledgeDocumentStatuses.Processing,
            UploadedBy = orgA.Owner.Id,
        };
        seedCtx.KnowledgeDocuments.Add(document);
        await seedCtx.SaveChangesAsync();

        var chunkId = Guid.NewGuid();
        var envelope = Envelope("document.ingestion.completed", orgId,
            $"{{\"documentId\":\"{document.Id}\",\"version\":1,\"chunkCount\":1,\"embeddingModel\":\"nomic-embed-text:latest\"," +
            $"\"chunks\":[{{\"id\":\"{chunkId}\",\"chunkIndex\":0,\"tokenCount\":12,\"overlapTokens\":0,\"text\":\"Leave is 21 days.\"}}]}}");

        await using var ctx = TestDb.Create(null, _dbName);
        var applier = new DocumentEventApplier(ctx, new StubAiService(), new NullNotifier(),
            NullLogger<DocumentEventApplier>.Instance);
        Assert.True(await applier.ApplyAsync(envelope, CancellationToken.None));
        // Duplicate delivery: no duplicate chunk rows.
        Assert.True(await applier.ApplyAsync(envelope, CancellationToken.None));

        await using var checkCtx = TestDb.Create(orgId, _dbName);
        var saved = await checkCtx.KnowledgeDocuments.FirstAsync(d => d.Id == document.Id);
        Assert.Equal(KnowledgeDocumentStatuses.Ready, saved.Status);
        Assert.Equal(1, saved.ChunkCount);
        Assert.Single(await checkCtx.KnowledgeChunks.ToListAsync());
    }

    [Fact]
    public async Task Applier_Failed_MarksFailed_WithErrorCode_AndIgnoresOtherOrgDocument()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();
        var docA = await SeedDocumentAsync(orgA.Organization.Id, orgA.Owner.Id, "handbook-a");
        await using var seedCtx = TestDb.Create(null, _dbName);
        var doc = await seedCtx.KnowledgeDocuments.IgnoreQueryFilters().FirstAsync(d => d.Id == docA);
        doc.Status = KnowledgeDocumentStatuses.Processing;
        await seedCtx.SaveChangesAsync();

        var failedEnvelope = Envelope("document.ingestion.failed", orgA.Organization.Id,
            $"{{\"documentId\":\"{docA}\",\"version\":1,\"error\":{{\"code\":\"extraction_failed\",\"message\":\"No text.\"}}}}");
        var wrongOrgEnvelope = Envelope("document.ingestion.failed", orgB.Organization.Id,
            $"{{\"documentId\":\"{docA}\",\"version\":1,\"error\":{{\"code\":\"extraction_failed\",\"message\":\"No text.\"}}}}");

        await using var ctx = TestDb.Create(null, _dbName);
        var applier = new DocumentEventApplier(ctx, new StubAiService(), new NullNotifier(),
            NullLogger<DocumentEventApplier>.Instance);
        Assert.False(await applier.ApplyAsync(wrongOrgEnvelope, CancellationToken.None));
        Assert.True(await applier.ApplyAsync(failedEnvelope, CancellationToken.None));

        await using var checkCtx = TestDb.Create(orgA.Organization.Id, _dbName);
        var saved = await checkCtx.KnowledgeDocuments.FirstAsync(d => d.Id == docA);
        Assert.Equal(KnowledgeDocumentStatuses.Failed, saved.Status);
        Assert.Equal("extraction_failed", saved.ErrorCode);
    }

    [Fact]
    public async Task Applier_Completed_DeletesSupersededVersionPoints()
    {
        var (orgA, _) = await SeedTwoOrgsAsync();
        var orgId = orgA.Organization.Id;
        await using var seedCtx = TestDb.Create(null, _dbName);
        var v1 = new KnowledgeDocument
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            Title = "H",
            OriginalFileName = "h.txt",
            FileType = KnowledgeFileTypes.Txt,
            FileSizeBytes = 50,
            StoragePath = "x",
            Language = "ar",
            Version = 1,
            LogicalDocumentKey = "h",
            Status = KnowledgeDocumentStatuses.Ready,
            UploadedBy = orgA.Owner.Id,
        };
        var v2 = new KnowledgeDocument
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            Title = "H",
            OriginalFileName = "h.txt",
            FileType = KnowledgeFileTypes.Txt,
            FileSizeBytes = 60,
            StoragePath = "x",
            Language = "ar",
            Version = 2,
            PreviousVersionId = v1.Id,
            LogicalDocumentKey = "h",
            Status = KnowledgeDocumentStatuses.Processing,
            UploadedBy = orgA.Owner.Id,
        };
        seedCtx.KnowledgeDocuments.AddRange(v1, v2);
        await seedCtx.SaveChangesAsync();

        var stub = new StubAiService();
        var envelope = Envelope("document.ingestion.completed", orgId,
            $"{{\"documentId\":\"{v2.Id}\",\"version\":2,\"chunkCount\":0,\"chunks\":[]}}");
        await using var ctx = TestDb.Create(null, _dbName);
        var applier = new DocumentEventApplier(ctx, stub, new NullNotifier(),
            NullLogger<DocumentEventApplier>.Instance);
        Assert.True(await applier.ApplyAsync(envelope, CancellationToken.None));
        Assert.Contains(1, stub.DeletedVersions);
    }
}
