using Xunit;
using System.Linq.Expressions;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Common.Services;
using Nexus.Application.Knowledge.Commands;
using Nexus.Application.Memory.Queries;
using Nexus.Domain.Authorization;
using Nexus.Domain.Executions;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Memory;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Tests;

/// <summary>
/// Phase 5 handler tests: upload validation + versioning, ask 422/404/202,
/// delete conflict. Repositories are LINQ-to-Objects fakes (tenant
/// isolation itself is proven by the Infrastructure tests against the
/// real EfRepository + global query filters).
/// </summary>
public sealed class KnowledgeApplicationTests
{
    // ---------- fakes ----------

    private sealed class FakeRepository<T> : IRepository<T> where T : class
    {
        private readonly List<T> _items = new();

        public IQueryable<T> Query() => _items.AsQueryable();

        public IQueryable<T> QueryUnfiltered() => _items.AsQueryable();

        public Task<T?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_items.FirstOrDefault(e => IdOf(e) == id));

        public Task<T?> GetByIdUnfilteredAsync(Guid id, CancellationToken ct = default) =>
            GetByIdAsync(id, ct);

        public Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
            Task.FromResult(_items.AsQueryable().FirstOrDefault(predicate));

        public Task<T?> FirstOrDefaultUnfilteredAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
            FirstOrDefaultAsync(predicate, ct);

        public Task<bool> AnyAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
            Task.FromResult(_items.AsQueryable().Any(predicate));

        public Task<bool> AnyUnfilteredAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
            AnyAsync(predicate, ct);

        public Task<int> CountAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
            Task.FromResult(_items.AsQueryable().Count(predicate));

        public Task<PagedResult<T>> ListAsync(
            Expression<Func<T, bool>>? predicate, int page, int pageSize,
            Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
            CancellationToken ct = default)
        {
            var query = _items.AsQueryable();
            if (predicate is not null)
            {
                query = query.Where(predicate);
            }

            var total = query.Count();
            if (orderBy is not null)
            {
                query = orderBy(query);
            }

            var items = query.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(new PagedResult<T>
            {
                Items = items,
                Page = page,
                PageSize = pageSize,
                TotalItems = total,
            });
        }

        public Task<PagedResult<T>> ListUnfilteredAsync(
            Expression<Func<T, bool>>? predicate, int page, int pageSize,
            Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
            CancellationToken ct = default) =>
            ListAsync(predicate, page, pageSize, orderBy, ct);

        public Task AddAsync(T entity, CancellationToken ct = default)
        {
            _items.Add(entity);
            return Task.CompletedTask;
        }

        public void Update(T entity)
        {
        }

        public void Remove(T entity) => _items.Remove(entity);

        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);

        private static Guid IdOf(T entity)
        {
            var property = typeof(T).GetProperty("Id");
            return property is null ? Guid.Empty : (Guid)property.GetValue(entity)!;
        }
    }

    private sealed class FakePublisher : IExecutionCommandPublisher
    {
        public List<(string RoutingKey, string Payload, string Exchange)> Published { get; } = new();

        public Task PublishAsync(string routingKey, string payloadJson, Guid? organizationId,
            string exchange = "nexus.events", CancellationToken ct = default)
        {
            Published.Add((routingKey, payloadJson, exchange));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStorage : IKnowledgeFileStorage
    {
        public List<string> Saved { get; } = new();

        public Task<string> SaveAsync(Guid organizationId, Guid documentId, int version,
            string fileName, byte[] bytes, CancellationToken ct = default)
        {
            var path = $"{organizationId}/{documentId}/v{version}/{fileName}";
            Saved.Add(path);
            return Task.FromResult(path);
        }

        public Task DeleteDocumentAsync(Guid organizationId, Guid documentId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteVersionAsync(Guid organizationId, Guid documentId, int version, CancellationToken ct = default) =>
            Task.CompletedTask;

        public string SafeFileName(string fileName) => fileName;
    }

    private sealed class FakeIdempotency : IIdempotencyStore
    {
        private readonly Dictionary<string, IdempotencyRecord> _records = new();

        public Task<IdempotencyRecord?> GetAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(_records.GetValueOrDefault(key));

        public Task SetAsync(string key, IdempotencyRecord record, CancellationToken ct = default)
        {
            _records[key] = record;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAudit : IAuditLogWriter
    {
        public Task WriteAsync(string action, Guid organizationId, Guid? userId, string entityType,
            Guid entityId, string detailsJson, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeSnapshotBuilder : IAgentConfigSnapshotBuilder
    {
        public Task<Dictionary<string, object?>> BuildAsync(Guid organizationId, CancellationToken ct = default) =>
            Task.FromResult(new Dictionary<string, object?>());
    }

    private sealed class FakeOrgAccess : IOrgAccessService
    {
        public IReadOnlyList<string> Roles { get; set; } = new[] { RoleNames.Owner };

        public Task<OrganizationMembership?> GetActiveMembershipAsync(Guid userId, Guid organizationId, CancellationToken ct = default) =>
            Task.FromResult<OrganizationMembership?>(null);

        public Task<IReadOnlyList<string>> GetRoleNamesAsync(Guid userId, Guid organizationId, CancellationToken ct = default) =>
            Task.FromResult(Roles);

        public Task<IReadOnlyList<string>> GetPermissionsAsync(Guid userId, Guid organizationId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<Guid?> GetDefaultOrganizationIdAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
    }

    private sealed class FakeAiService : IAiServiceClient
    {
        public List<int> DeletedVersions { get; } = new();

        public Task<bool> CancelExecutionAsync(Guid executionId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<bool> StartExecutionAsync(Guid executionId, Guid organizationId, Guid userId, string task,
            string language = "ar", string? inputJson = null, CancellationToken ct = default) =>
            Task.FromResult(true);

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

    // ---------- setup ----------

    private static (Guid OrgId, Guid UserId) Ids() => (Guid.NewGuid(), Guid.NewGuid());

    private static FakeRepository<Organization> OrgRepo(Guid orgId)
    {
        var repo = new FakeRepository<Organization>();
        repo.AddAsync(new Organization { Id = orgId, Name = "Acme", Slug = "acme", DefaultLanguage = "ar" }).Wait();
        return repo;
    }

    // ---------- upload ----------

    [Fact]
    public async Task Upload_RejectsOversizeFile_WithFileTooLarge()
    {
        var (orgId, userId) = Ids();
        var handler = new UploadKnowledgeDocumentCommandHandler(
            new FakeRepository<KnowledgeDocument>(), OrgRepo(orgId),
            new FakeStorage(), new FakePublisher(), new FakeIdempotency(), new FakeAudit());

        var bytes = new byte[KnowledgeFileTypes.MaxFileSizeBytes + 1];
        var result = await handler.Handle(new UploadKnowledgeDocumentCommand(
            orgId, userId, bytes, "big.pdf", null, null, null), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("file_too_large", result.ErrorCode);
    }

    [Fact]
    public async Task Upload_RejectsUnsupportedType_WithUnsupportedMediaType()
    {
        var (orgId, userId) = Ids();
        var handler = new UploadKnowledgeDocumentCommandHandler(
            new FakeRepository<KnowledgeDocument>(), OrgRepo(orgId),
            new FakeStorage(), new FakePublisher(), new FakeIdempotency(), new FakeAudit());

        var result = await handler.Handle(new UploadKnowledgeDocumentCommand(
            orgId, userId, new byte[] { 1, 2, 3 }, "run.exe", null, null, null), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("unsupported_media_type", result.ErrorCode);
    }

    [Fact]
    public async Task Upload_Accepts50MiBExactly_AndPublishesDocumentIngest()
    {
        var (orgId, userId) = Ids();
        var docs = new FakeRepository<KnowledgeDocument>();
        var publisher = new FakePublisher();
        var handler = new UploadKnowledgeDocumentCommandHandler(
            docs, OrgRepo(orgId), new FakeStorage(), publisher, new FakeIdempotency(), new FakeAudit());

        var bytes = new byte[KnowledgeFileTypes.MaxFileSizeBytes];
        var result = await handler.Handle(new UploadKnowledgeDocumentCommand(
            orgId, userId, bytes, "handbook.pdf", "Handbook", "ar", null), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value!.Version);
        Assert.Equal("processing", result.Value.Status); // Uploaded -> Processing on dispatch.
        Assert.Contains(publisher.Published, p => p.RoutingKey == "document.ingest" && p.Exchange == "nexus.commands");
        Assert.Contains(publisher.Published, p => p.RoutingKey == "document.uploaded");
    }

    [Fact]
    public async Task Upload_SameFileName_CreatesNewVersion_WithPreviousVersionId()
    {
        var (orgId, userId) = Ids();
        var docs = new FakeRepository<KnowledgeDocument>();
        var handler = new UploadKnowledgeDocumentCommandHandler(
            docs, OrgRepo(orgId), new FakeStorage(), new FakePublisher(), new FakeIdempotency(), new FakeAudit());

        var first = await handler.Handle(new UploadKnowledgeDocumentCommand(
            orgId, userId, new byte[] { 1 }, "handbook.pdf", null, null, null), CancellationToken.None);
        var second = await handler.Handle(new UploadKnowledgeDocumentCommand(
            orgId, userId, new byte[] { 2 }, "handbook.pdf", null, null, null), CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(2, second.Value!.Version);
        Assert.NotEqual(first.Value!.Id, second.Value.Id); // New row per entities §9.1.
        var secondRow = await docs.GetByIdAsync(second.Value.Id);
        Assert.Equal(first.Value.Id, secondRow!.PreviousVersionId);
    }

    [Fact]
    public async Task Upload_IdempotencyReplay_ReturnsSameDocument()
    {
        var (orgId, userId) = Ids();
        var docs = new FakeRepository<KnowledgeDocument>();
        var idempotency = new FakeIdempotency();
        var handler = new UploadKnowledgeDocumentCommandHandler(
            docs, OrgRepo(orgId), new FakeStorage(), new FakePublisher(), idempotency, new FakeAudit());

        var command = new UploadKnowledgeDocumentCommand(
            orgId, userId, new byte[] { 1, 2 }, "a.txt", null, null, "key-1");
        var first = await handler.Handle(command, CancellationToken.None);
        var second = await handler.Handle(command, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value!.Id, second.Value!.Id);
        Assert.Equal(1, (await docs.ListAsync(null, 1, 100)).TotalItems);
    }

    // ---------- ask ----------

    private static async Task<(AskKnowledgeCommandHandler Handler, FakeRepository<KnowledgeDocument> Docs,
        FakeRepository<Execution> Executions, FakeRepository<Conversation> Conversations,
        FakePublisher Publisher)> AskSetupAsync(Guid orgId, Guid userId, bool seedReadyDoc)
    {
        var docs = new FakeRepository<KnowledgeDocument>();
        var conversations = new FakeRepository<Conversation>();
        var messages = new FakeRepository<ConversationMessage>();
        var executions = new FakeRepository<Execution>();
        var publisher = new FakePublisher();
        if (seedReadyDoc)
        {
            await docs.AddAsync(new KnowledgeDocument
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
                LogicalDocumentKey = "handbook",
                Status = KnowledgeDocumentStatuses.Ready,
                ChunkCount = 3,
                UploadedBy = userId,
            });
        }

        var handler = new AskKnowledgeCommandHandler(
            OrgRepo(orgId), docs, conversations, messages, executions,
            new FakeSnapshotBuilder(), publisher, new FakeIdempotency(), new FakeAudit(), new FakeOrgAccess());
        return (handler, docs, executions, conversations, publisher);
    }

    [Fact]
    public async Task Ask_422_WhenNoIndexedDocuments()
    {
        var (orgId, userId) = Ids();
        var (handler, _, _, _, _) = await AskSetupAsync(orgId, userId, seedReadyDoc: false);

        var result = await handler.Handle(new AskKnowledgeCommand(
            orgId, userId, "What is the leave policy?", "ar", null, null, null, null), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("unprocessable", result.ErrorCode);
    }

    [Fact]
    public async Task Ask_404_ForForeignDocumentId()
    {
        var (orgId, userId) = Ids();
        var (handler, _, _, _, _) = await AskSetupAsync(orgId, userId, seedReadyDoc: true);

        var result = await handler.Handle(new AskKnowledgeCommand(
            orgId, userId, "What is the leave policy?", "ar",
            new[] { Guid.NewGuid() }, null, null, null), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("not_found", result.ErrorCode);
    }

    [Fact]
    public async Task Ask_202Shape_WithReadyDoc_CreatesExecutionConversationAndMessage()
    {
        var (orgId, userId) = Ids();
        var (handler, _, executions, conversations, publisher) = await AskSetupAsync(orgId, userId, seedReadyDoc: true);

        var result = await handler.Handle(new AskKnowledgeCommand(
            orgId, userId, "What is the leave policy?", "ar", null, 5, null, null), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.NotEqual(Guid.Empty, result.Value!.ExecutionId);
        Assert.NotEqual(Guid.Empty, result.Value.ConversationId);
        Assert.Equal("queued", result.Value.Status);
        Assert.Contains(publisher.Published, p => p.RoutingKey == "execution.start");
        Assert.Contains(publisher.Published, p => p.RoutingKey == "knowledge.asked");

        var execution = await executions.GetByIdAsync(result.Value.ExecutionId);
        Assert.NotNull(execution);
        Assert.Contains("knowledge_question", execution!.InputJson!);
        var conversation = await conversations.GetByIdAsync(result.Value.ConversationId);
        Assert.NotNull(conversation);
    }

    // ---------- delete ----------

    [Fact]
    public async Task Delete_409_WhenRunningExecutionReferencesDocument()
    {
        var (orgId, userId) = Ids();
        var docs = new FakeRepository<KnowledgeDocument>();
        var document = new KnowledgeDocument
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            Title = "H",
            OriginalFileName = "h.pdf",
            FileType = KnowledgeFileTypes.Pdf,
            FileSizeBytes = 10,
            StoragePath = "x",
            Language = "ar",
            Version = 1,
            LogicalDocumentKey = "h",
            Status = KnowledgeDocumentStatuses.Ready,
            UploadedBy = userId,
        };
        await docs.AddAsync(document);
        var executions = new FakeRepository<Execution>();
        await executions.AddAsync(new Execution
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            TriggeredBy = userId,
            Status = ExecutionStatuses.Running,
            InputJson = $"{{\"documentIds\":[\"{document.Id}\"]}}",
        });
        var handler = new DeleteKnowledgeDocumentCommandHandler(
            docs, new FakeRepository<KnowledgeChunk>(), executions,
            new FakeStorage(), new FakeAiService(), new FakeAudit());

        var result = await handler.Handle(
            new DeleteKnowledgeDocumentCommand(orgId, userId, document.Id), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("conflict", result.ErrorCode);
    }

    [Fact]
    public async Task Delete_SoftDeletes_AndDeletesQdrantPointsPerVersion()
    {
        var (orgId, userId) = Ids();
        var docs = new FakeRepository<KnowledgeDocument>();
        var document = new KnowledgeDocument
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            Title = "H",
            OriginalFileName = "h.pdf",
            FileType = KnowledgeFileTypes.Pdf,
            FileSizeBytes = 10,
            StoragePath = "x",
            Language = "ar",
            Version = 1,
            LogicalDocumentKey = "h",
            Status = KnowledgeDocumentStatuses.Ready,
            UploadedBy = userId,
        };
        await docs.AddAsync(document);
        var aiService = new FakeAiService();
        var handler = new DeleteKnowledgeDocumentCommandHandler(
            docs, new FakeRepository<KnowledgeChunk>(), new FakeRepository<Execution>(),
            new FakeStorage(), aiService, new FakeAudit());

        var result = await handler.Handle(
            new DeleteKnowledgeDocumentCommand(orgId, userId, document.Id), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Contains(1, aiService.DeletedVersions);
        var deleted = await docs.GetByIdAsync(document.Id);
        Assert.True(deleted!.IsDeleted);
    }

    // ---------- memory list visibility ----------

    [Fact]
    public async Task ListConversations_Member_SeesOnlyOwn()
    {
        var (orgId, userId) = Ids();
        var otherUser = Guid.NewGuid();
        var conversations = new FakeRepository<Conversation>();
        await conversations.AddAsync(new Conversation
        {
            Id = Guid.NewGuid(), OrganizationId = orgId, UserId = userId, Title = "mine", Language = "ar",
        });
        await conversations.AddAsync(new Conversation
        {
            Id = Guid.NewGuid(), OrganizationId = orgId, UserId = otherUser, Title = "theirs", Language = "ar",
        });
        var orgAccess = new FakeOrgAccess { Roles = new[] { RoleNames.Member } };
        var handler = new ListConversationsQueryHandler(conversations, orgAccess);

        var page = await handler.Handle(
            new ListConversationsQuery(orgId, userId, new PaginationRequest(1, 20)), CancellationToken.None);

        Assert.Single(page.Items);
        Assert.Equal("mine", page.Items[0].Title);
    }
}
