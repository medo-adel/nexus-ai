using Xunit;
using System.Linq.Expressions;
using System.Text.Json;
using Nexus.Application.Approvals.Commands;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Executions.Commands;
using Nexus.Application.Tasks.Commands;
using Nexus.Application.Tasks.DTOs;
using Nexus.Application.Workflows.Commands;
using Nexus.Application.Workflows.DTOs;
using Nexus.Domain.Agents;
using Nexus.Domain.Approvals;
using Nexus.Domain.Authorization;
using Nexus.Domain.Executions;
using Nexus.Domain.Organizations;
using Nexus.Domain.Workflows;
using DomainTask = Nexus.Domain.Workflows.Task;

namespace Nexus.Application.Tests;

/// <summary>
/// Phase 6 handler tests: workflow CRUD/versioning, execute/idempotency,
/// two-approver decide (one approval insufficient — proven), checkpoint
/// retry, tasks. Repositories are LINQ-to-Objects fakes (tenant
/// isolation itself is proven by the Infrastructure tests).
/// </summary>
public sealed class WorkflowApplicationTests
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
            CancellationToken ct = default) =>
            ListInternalAsync(predicate, page, pageSize, orderBy);

        public Task<PagedResult<T>> ListUnfilteredAsync(
            Expression<Func<T, bool>>? predicate, int page, int pageSize,
            Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
            CancellationToken ct = default) =>
            ListInternalAsync(predicate, page, pageSize, orderBy);

        private Task<PagedResult<T>> ListInternalAsync(
            Expression<Func<T, bool>>? predicate, int page, int pageSize,
            Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy)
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

        private static Guid IdOf(T entity) => (Guid)entity.GetType().GetProperty("Id")!.GetValue(entity)!;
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
        public List<(string Action, string DetailsJson)> Entries { get; } = new();

        public Task WriteAsync(string action, Guid organizationId, Guid? userId, string entityType,
            Guid entityId, string detailsJson, CancellationToken ct = default)
        {
            Entries.Add((action, detailsJson));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSnapshotBuilder : IAgentConfigSnapshotBuilder
    {
        public Task<Dictionary<string, object?>> BuildAsync(Guid organizationId, CancellationToken ct = default) =>
            Task.FromResult(new Dictionary<string, object?>());
    }

    private sealed class FakeAiService : IAiServiceClient
    {
        public bool RetryFromCheckpointResult { get; set; } = true;
        public string? ExecutionStatus { get; set; }
        public List<Guid> StartedFromStart { get; } = new();
        public List<(Guid ExecutionId, Guid ApprovalId, Guid? Approver, int? Count)> ResumeApprovals { get; } = new();

        public Task<bool> CancelExecutionAsync(Guid executionId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<bool> StartExecutionAsync(Guid executionId, Guid organizationId, Guid userId, string task,
            string language = "ar", string? inputJson = null, CancellationToken ct = default)
        {
            StartedFromStart.Add(executionId);
            return Task.FromResult(true);
        }

        public Task<bool> ResumeApprovalAsync(Guid executionId, Guid approvalId, string decision, string? comment,
            Guid? approverUserId = null, int? approvalsReceivedCount = null,
            CancellationToken ct = default)
        {
            ResumeApprovals.Add((executionId, approvalId, approverUserId, approvalsReceivedCount));
            return Task.FromResult(true);
        }

        public Task<bool> RetryFromCheckpointAsync(Guid executionId, CancellationToken ct = default) =>
            Task.FromResult(RetryFromCheckpointResult);

        public Task<bool> ExpireApprovalAsync(Guid executionId, string outcome, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<AiServiceExecutionStatus?> GetExecutionStatusAsync(Guid executionId, CancellationToken ct = default) =>
            Task.FromResult<AiServiceExecutionStatus?>(ExecutionStatus is null
                ? null
                : new AiServiceExecutionStatus(ExecutionStatus, null, null, Array.Empty<AiServiceStepStatus>()));
    }

    // ---------- setup ----------

    private static (Guid OrgId, Guid UserId) Ids() => (Guid.NewGuid(), Guid.NewGuid());

    private static FakeRepository<Organization> OrgRepo(Guid orgId)
    {
        var repo = new FakeRepository<Organization>();
        repo.AddAsync(new Organization { Id = orgId, Name = "Acme", Slug = "acme", DefaultLanguage = "ar" }).Wait();
        return repo;
    }

    private static FakeRepository<Agent> AgentRepo(Guid orgId, string status = AgentStatuses.Active)
    {
        var repo = new FakeRepository<Agent>();
        foreach (var type in new[] { AgentTypes.Research, AgentTypes.Documentation, AgentTypes.Reviewer })
        {
            repo.AddAsync(new Agent
            {
                Id = Guid.NewGuid(), OrganizationId = orgId, AgentType = type,
                Name = type, Status = status,
            }).Wait();
        }

        return repo;
    }

    private static Agent ResearchAgent(FakeRepository<Agent> repo, Guid orgId) =>
        repo.Query().First(a => a.OrganizationId == orgId && a.AgentType == AgentTypes.Research);

    private static WorkflowDefinitionUpsertModel Model(
        Guid researchId, string mode = "sequential", string name = "Weekly report") => new(
            name, "desc", "active", mode,
            new[]
            {
                new WorkflowStepModel("step-1", "Research", researchId, AgentTypes.Research,
                    Array.Empty<string>(), null, false, false, "standard", 300, 2, null),
                new WorkflowStepModel("step-2", "Draft", null, AgentTypes.Documentation,
                    new[] { "step-1" }, null, false, false, "standard", 300, 2, null),
            },
            3600, 50, "Cancel", false);

    private static WorkflowDefinitionUpsertModel CyclicModel(Guid researchId) => new(
        "Cycle", null, "active", "parallel",
        new[]
        {
            new WorkflowStepModel("step-1", "A", researchId, AgentTypes.Research,
                new[] { "step-2" }, null, false, false, "standard", null, 0, null),
            new WorkflowStepModel("step-2", "B", null, AgentTypes.Documentation,
                new[] { "step-1" }, null, false, false, "standard", null, 0, null),
        },
        3600, 50, "Cancel", false);

    // ---------- workflow create / validate ----------

    [Fact]
    public async Task Create_Succeeds_AndResolvesAgentIdByType()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var handler = new CreateWorkflowDefinitionCommandHandler(
            new FakeRepository<WorkflowDefinition>(), agents, OrgRepo(orgId),
            new FakeIdempotency(), new FakeAudit());

        var result = await handler.Handle(
            new CreateWorkflowDefinitionCommand(orgId, Model(ResearchAgent(agents, orgId).Id), UserId: userId), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(1, result.Value!.Version);
        Assert.Equal("active", result.Value.Status);
        // step-2 had no agentId in the request: resolved to the org's documentation agent.
        Assert.NotNull(result.Value.Steps[1].AgentId);
    }

    [Fact]
    public async Task Create_RejectsCycle_WithUnprocessable()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var handler = new CreateWorkflowDefinitionCommandHandler(
            new FakeRepository<WorkflowDefinition>(), agents, OrgRepo(orgId),
            new FakeIdempotency(), new FakeAudit());

        var result = await handler.Handle(
            new CreateWorkflowDefinitionCommand(orgId, CyclicModel(ResearchAgent(agents, orgId).Id), UserId: userId), default);
        Assert.False(result.IsSuccess);
        Assert.Equal("unprocessable", result.ErrorCode);
        Assert.Contains("dependency_cycle", result.ErrorMessage);
    }

    [Fact]
    public async Task Create_RejectsUnknownAgentId_WithUnprocessable()
    {
        var (orgId, userId) = Ids();
        var handler = new CreateWorkflowDefinitionCommandHandler(
            new FakeRepository<WorkflowDefinition>(), AgentRepo(orgId), OrgRepo(orgId),
            new FakeIdempotency(), new FakeAudit());

        var result = await handler.Handle(
            new CreateWorkflowDefinitionCommand(orgId, Model(Guid.NewGuid()), UserId: userId), default);
        Assert.False(result.IsSuccess);
        Assert.Equal("unprocessable", result.ErrorCode);
        Assert.Contains("unknown agentId", result.ErrorMessage);
    }

    [Fact]
    public async Task Create_RejectsNonActiveAgent_WithUnprocessable()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId, status: AgentStatuses.Draft);
        var handler = new CreateWorkflowDefinitionCommandHandler(
            new FakeRepository<WorkflowDefinition>(), agents, OrgRepo(orgId),
            new FakeIdempotency(), new FakeAudit());

        var result = await handler.Handle(
            new CreateWorkflowDefinitionCommand(orgId, Model(ResearchAgent(agents, orgId).Id), UserId: userId), default);
        Assert.False(result.IsSuccess);
        Assert.Equal("unprocessable", result.ErrorCode);
        Assert.Contains("not active", result.ErrorMessage);
    }

    [Fact]
    public async Task Create_RejectsDuplicateName_WithConflict()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var definitions = new FakeRepository<WorkflowDefinition>();
        var handler = new CreateWorkflowDefinitionCommandHandler(
            definitions, agents, OrgRepo(orgId), new FakeIdempotency(), new FakeAudit());

        var first = await handler.Handle(
            new CreateWorkflowDefinitionCommand(orgId, Model(ResearchAgent(agents, orgId).Id), UserId: userId), default);
        Assert.True(first.IsSuccess);

        var second = await handler.Handle(
            new CreateWorkflowDefinitionCommand(orgId, Model(ResearchAgent(agents, orgId).Id), UserId: userId), default);
        Assert.False(second.IsSuccess);
        Assert.Equal("conflict", second.ErrorCode);
    }

    [Fact]
    public async Task Create_IdempotencyKey_ReplaysSameDefinition()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var handler = new CreateWorkflowDefinitionCommandHandler(
            new FakeRepository<WorkflowDefinition>(), agents, OrgRepo(orgId),
            new FakeIdempotency(), new FakeAudit());

        var first = await handler.Handle(
            new CreateWorkflowDefinitionCommand(orgId, Model(ResearchAgent(agents, orgId).Id), "key-1", userId), default);
        var second = await handler.Handle(
            new CreateWorkflowDefinitionCommand(orgId, Model(ResearchAgent(agents, orgId).Id), "key-1", userId), default);
        Assert.True(first.IsSuccess && second.IsSuccess);
        Assert.Equal(first.Value!.Id, second.Value!.Id);
    }

    // ---------- workflow versioning ----------

    private static async Task<(FakeRepository<WorkflowDefinition> Definitions, WorkflowDefinition V1)>
        SeedDefinitionAsync(Guid orgId, Guid userId, FakeRepository<Agent> agents)
    {
        var definitions = new FakeRepository<WorkflowDefinition>();
        var create = new CreateWorkflowDefinitionCommandHandler(
            definitions, agents, OrgRepo(orgId), new FakeIdempotency(), new FakeAudit());
        var result = await create.Handle(
            new CreateWorkflowDefinitionCommand(orgId, Model(ResearchAgent(agents, orgId).Id), UserId: userId), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return (definitions, definitions.Query().First(d => d.Id == result.Value!.Id));
    }

    [Fact]
    public async Task Update_CreatesNewVersion_AndGetVersionReturnsIt()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var (definitions, v1) = await SeedDefinitionAsync(orgId, userId, agents);

        var update = new UpdateWorkflowDefinitionCommandHandler(definitions, agents, new FakeAudit());
        var updated = await update.Handle(
            new UpdateWorkflowDefinitionCommand(orgId, v1.Id, Model(ResearchAgent(agents, orgId).Id) with { Description = "v2" }, userId), default);
        Assert.True(updated.IsSuccess, updated.ErrorMessage);
        Assert.Equal(2, updated.Value!.Version);
        Assert.Equal("v2", updated.Value.Description);

        var get = new GetWorkflowDefinitionQueryHandler(definitions);
        var v1Result = await get.Handle(new GetWorkflowDefinitionQuery(orgId, v1.Id, Version: 1), default);
        Assert.True(v1Result.IsSuccess);
        Assert.Equal(1, v1Result.Value!.Version);
        Assert.Equal("desc", v1Result.Value.Description);

        var latest = await get.Handle(new GetWorkflowDefinitionQuery(orgId, v1.Id), default);
        Assert.Equal(2, latest.Value!.Version);
    }

    [Fact]
    public async Task Update_Archived_ReturnsConflict()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var (definitions, v1) = await SeedDefinitionAsync(orgId, userId, agents);
        v1.Status = WorkflowDefinitionStatuses.Archived;

        var update = new UpdateWorkflowDefinitionCommandHandler(definitions, agents, new FakeAudit());
        var result = await update.Handle(
            new UpdateWorkflowDefinitionCommand(orgId, v1.Id, Model(ResearchAgent(agents, orgId).Id), userId), default);
        Assert.False(result.IsSuccess);
        Assert.Equal("conflict", result.ErrorCode);
    }

    [Fact]
    public async Task Patch_ChangesStatusOnly_AndKeepsSteps()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var (definitions, v1) = await SeedDefinitionAsync(orgId, userId, agents);

        var patch = new PatchWorkflowDefinitionCommandHandler(definitions, new FakeAudit());
        var result = await patch.Handle(
            new PatchWorkflowDefinitionCommand(orgId, v1.Id, new WorkflowDefinitionPatchModel(null, null, "archived"), userId), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("archived", result.Value!.Status);
        Assert.Equal(2, result.Value.Steps.Count);
        Assert.Equal(1, result.Value.Version); // PATCH never creates a version
    }

    [Fact]
    public async Task Delete_Conflicts_WhenRunningExecutionExists()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var (definitions, v1) = await SeedDefinitionAsync(orgId, userId, agents);
        var executions = new FakeRepository<Execution>();
        await executions.AddAsync(new Execution
        {
            OrganizationId = orgId, WorkflowDefinitionId = v1.Id,
            WorkflowDefinitionVersion = 1, TriggeredBy = userId, Status = ExecutionStatuses.Running,
        });

        var delete = new DeleteWorkflowDefinitionCommandHandler(definitions, executions, new FakeAudit());
        var result = await delete.Handle(new DeleteWorkflowDefinitionCommand(orgId, v1.Id), default);
        Assert.False(result.IsSuccess);
        Assert.Equal("conflict", result.ErrorCode);
    }

    // ---------- workflow execute ----------

    [Fact]
    public async Task Execute_Returns202_WithDefinitionIdAndVersion_AndPublishesDefinition()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var (definitions, v1) = await SeedDefinitionAsync(orgId, userId, agents);
        var publisher = new FakePublisher();
        var handler = new ExecuteWorkflowCommandHandler(
            definitions, agents, new FakeRepository<Execution>(), OrgRepo(orgId),
            new FakeSnapshotBuilder(), publisher, new FakeIdempotency(), new FakeAudit());

        var result = await handler.Handle(
            new ExecuteWorkflowCommand(orgId, v1.Id,
                new WorkflowExecuteModel(JsonDocument.Parse("{\"topic\":\"Q4 sales\"}").RootElement.Clone(), "normal"),
                "exec-key-1", userId), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(v1.Id, result.Value!.WorkflowId);
        Assert.Equal(1, result.Value.WorkflowVersion);
        Assert.Equal("queued", result.Value.Status);

        var start = publisher.Published.First(p => p.RoutingKey == "execution.start");
        using var doc = JsonDocument.Parse(start.Payload);
        var data = doc.RootElement.GetProperty("data");
        Assert.True(data.TryGetProperty("workflowDefinition", out var definitionJson));
        Assert.Equal("sequential", definitionJson.GetProperty("mode").GetString());
        Assert.Equal(2, definitionJson.GetProperty("steps").GetArrayLength());

        // Idempotency replay: same key returns the same execution.
        var replay = await handler.Handle(
            new ExecuteWorkflowCommand(orgId, v1.Id,
                new WorkflowExecuteModel(JsonDocument.Parse("{\"topic\":\"Q4 sales\"}").RootElement.Clone(), "normal"),
                "exec-key-1", userId), default);
        Assert.True(replay.IsSuccess);
        Assert.Equal(result.Value.Id, replay.Value!.Id);
    }

    [Fact]
    public async Task Execute_DraftDefinition_ReturnsConflict()
    {
        var (orgId, userId) = Ids();
        var agents = AgentRepo(orgId);
        var (definitions, v1) = await SeedDefinitionAsync(orgId, userId, agents);
        v1.Status = WorkflowDefinitionStatuses.Draft;

        var handler = new ExecuteWorkflowCommandHandler(
            definitions, agents, new FakeRepository<Execution>(), OrgRepo(orgId),
            new FakeSnapshotBuilder(), new FakePublisher(), new FakeIdempotency(), new FakeAudit());
        var result = await handler.Handle(
            new ExecuteWorkflowCommand(orgId, v1.Id, new WorkflowExecuteModel(null, null), UserId: userId), default);
        Assert.False(result.IsSuccess);
        Assert.Equal("conflict", result.ErrorCode);
    }

    // ---------- two-approver decide ----------

    private static (FakeRepository<Approval> Approvals, FakeRepository<ApprovalHistory> History,
        FakeRepository<Execution> Executions, FakeAiService Ai, FakePublisher Publisher, FakeAudit Audit)
        TwoApproverSetup(Guid orgId, Guid executionId)
    {
        var approvals = new FakeRepository<Approval>();
        var history = new FakeRepository<ApprovalHistory>();
        var executions = new FakeRepository<Execution>();
        approvals.AddAsync(new Approval
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            ExecutionId = executionId,
            Title = "Pay supplier",
            Summary = "Approve a payment.",
            Status = ApprovalStatuses.Pending,
            RequiredApprovals = 2,
            ApprovalKind = "financial",
            ExpiresAt = DateTime.UtcNow.AddHours(24),
        }).Wait();
        executions.AddAsync(new Execution
        {
            Id = executionId, OrganizationId = orgId, TriggeredBy = Guid.NewGuid(),
            Status = ExecutionStatuses.WaitingApproval,
        }).Wait();
        return (approvals, history, executions, new FakeAiService(), new FakePublisher(), new FakeAudit());
    }

    private static DecideApprovalCommandHandler DecideHandler(
        FakeRepository<Approval> approvals, FakeRepository<ApprovalHistory> history,
        FakeRepository<Execution> executions, FakeAiService ai, FakePublisher publisher, FakeAudit audit) =>
        new(approvals, history, executions, new FakeRepository<WorkflowDefinition>(),
            publisher, new FakeIdempotency(), audit, ai);

    [Fact]
    public async Task Decide_TwoApprover_FirstApproval_LeavesWaiting_AndPublishesNothing()
    {
        var (orgId, _, userA) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var executionId = Guid.NewGuid();
        var (approvals, history, executions, ai, publisher, audit) = TwoApproverSetup(orgId, executionId);
        var approval = approvals.Query().First();
        var handler = DecideHandler(approvals, history, executions, ai, publisher, audit);

        var result = await handler.Handle(new DecideApprovalCommand(
            orgId, approval.Id, ApprovalDecisions.Approve, "OK.",
            UserId: userA, UserRoles: new[] { RoleNames.Admin }), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("pending", result.Value!.Status); // still waiting
        Assert.Equal(1, result.Value.ApprovalsReceived);
        Assert.Equal(2, result.Value.RequiredApprovals);
        Assert.Empty(publisher.Published.Where(p => p.RoutingKey == "approval.approved"));
        Assert.Empty(publisher.Published.Where(p => p.RoutingKey == "execution.approval_resumed"));
        Assert.Empty(ai.ResumeApprovals); // no REST resume before quorum
        Assert.Single(history.Query().Where(h => h.Action == "Approved"));
        var execution = executions.Query().First();
        Assert.Equal(ExecutionStatuses.WaitingApproval, execution.Status);
    }

    [Fact]
    public async Task Decide_TwoApprover_SameApproverTwice_IsConflict()
    {
        var (orgId, userA) = (Guid.NewGuid(), Guid.NewGuid());
        var executionId = Guid.NewGuid();
        var (approvals, history, executions, ai, publisher, audit) = TwoApproverSetup(orgId, executionId);
        var approval = approvals.Query().First();
        var handler = DecideHandler(approvals, history, executions, ai, publisher, audit);

        var first = await handler.Handle(new DecideApprovalCommand(
            orgId, approval.Id, ApprovalDecisions.Approve, "OK.",
            UserId: userA, UserRoles: new[] { RoleNames.Admin }), default);
        Assert.True(first.IsSuccess);

        var second = await handler.Handle(new DecideApprovalCommand(
            orgId, approval.Id, ApprovalDecisions.Approve, "OK again.",
            UserId: userA, UserRoles: new[] { RoleNames.Admin }), default);
        Assert.False(second.IsSuccess);
        Assert.Equal("conflict", second.ErrorCode);
        Assert.Contains("already approved", second.ErrorMessage);
    }

    [Fact]
    public async Task Decide_TwoApprover_SecondDistinctApprover_Completes_AndResumes()
    {
        var (orgId, userA, userB) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var executionId = Guid.NewGuid();
        var (approvals, history, executions, ai, publisher, audit) = TwoApproverSetup(orgId, executionId);
        var approval = approvals.Query().First();
        var handler = DecideHandler(approvals, history, executions, ai, publisher, audit);

        await handler.Handle(new DecideApprovalCommand(
            orgId, approval.Id, ApprovalDecisions.Approve, "OK.",
            UserId: userA, UserRoles: new[] { RoleNames.Admin }), default);
        var result = await handler.Handle(new DecideApprovalCommand(
            orgId, approval.Id, ApprovalDecisions.Approve, "OK.",
            UserId: userB, UserRoles: new[] { RoleNames.Owner }), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("approved", result.Value!.Status);
        Assert.Equal(2, result.Value.ApprovalsReceived);
        Assert.Equal(2, history.Query().Count(h => h.Action == "Approved"));
        Assert.Contains(publisher.Published, p => p.RoutingKey == "approval.approved");
        Assert.Contains(publisher.Published, p => p.RoutingKey == "execution.approval_resumed");
        Assert.Single(ai.ResumeApprovals);
        Assert.Equal(userB, ai.ResumeApprovals[0].Approver);
        Assert.Equal(2, ai.ResumeApprovals[0].Count);
        var execution = executions.Query().First();
        Assert.Equal(ExecutionStatuses.Running, execution.Status);
    }

    [Fact]
    public async Task Decide_TwoApprover_Reject_IsDecisive_Alone()
    {
        var (orgId, userA) = (Guid.NewGuid(), Guid.NewGuid());
        var executionId = Guid.NewGuid();
        var (approvals, history, executions, ai, publisher, audit) = TwoApproverSetup(orgId, executionId);
        var approval = approvals.Query().First();
        var handler = DecideHandler(approvals, history, executions, ai, publisher, audit);

        var result = await handler.Handle(new DecideApprovalCommand(
            orgId, approval.Id, ApprovalDecisions.Reject, "No.",
            UserId: userA, UserRoles: new[] { RoleNames.Admin }), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal("rejected", result.Value!.Status);
        var execution = executions.Query().First();
        Assert.Equal(ExecutionStatuses.Failed, execution.Status);
        Assert.Equal("approval_rejected", execution.ErrorCode);
    }

    // ---------- checkpoint retry ----------

    [Fact]
    public async Task Retry_CheckpointSuccess_DoesNotRestartFromStart()
    {
        var (orgId, userId) = Ids();
        var executions = new FakeRepository<Execution>();
        var execution = new Execution
        {
            OrganizationId = orgId, TriggeredBy = userId, Status = ExecutionStatuses.Failed,
            InputJson = "{\"task\":\"Do it.\"}",
        };
        await executions.AddAsync(execution);
        var ai = new FakeAiService { RetryFromCheckpointResult = true };
        var audit = new FakeAudit();
        var handler = new RetryExecutionCommandHandler(
            executions, new FakePublisher(), new FakeIdempotency(), ai, audit);

        var result = await handler.Handle(new RetryExecutionCommand(orgId, execution.Id, UserId: userId), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Empty(ai.StartedFromStart); // no from-start re-issue
        Assert.Contains(audit.Entries, e => e.DetailsJson.Contains("\"retryFrom\":\"checkpoint\""));
    }

    [Fact]
    public async Task Retry_CheckpointUnavailable_FallsBackToFromStart()
    {
        var (orgId, userId) = Ids();
        var executions = new FakeRepository<Execution>();
        var execution = new Execution
        {
            OrganizationId = orgId, TriggeredBy = userId, Status = ExecutionStatuses.Failed,
            InputJson = "{\"task\":\"Do it.\"}",
        };
        await executions.AddAsync(execution);
        var ai = new FakeAiService { RetryFromCheckpointResult = false, ExecutionStatus = null };
        var audit = new FakeAudit();
        var handler = new RetryExecutionCommandHandler(
            executions, new FakePublisher(), new FakeIdempotency(), ai, audit);

        var result = await handler.Handle(new RetryExecutionCommand(orgId, execution.Id, UserId: userId), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Single(ai.StartedFromStart);
        Assert.Contains(audit.Entries, e => e.DetailsJson.Contains("\"retryFrom\":\"start\""));
    }

    [Fact]
    public async Task Retry_CheckpointUnavailable_ButAlreadyRunning_DoesNotRestart()
    {
        var (orgId, userId) = Ids();
        var executions = new FakeRepository<Execution>();
        var execution = new Execution
        {
            OrganizationId = orgId, TriggeredBy = userId, Status = ExecutionStatuses.Failed,
            InputJson = "{\"task\":\"Do it.\"}",
        };
        await executions.AddAsync(execution);
        // The outbox command already resumed the run (AI record running).
        var ai = new FakeAiService { RetryFromCheckpointResult = false, ExecutionStatus = "running" };
        var handler = new RetryExecutionCommandHandler(
            executions, new FakePublisher(), new FakeIdempotency(), ai, new FakeAudit());

        var result = await handler.Handle(new RetryExecutionCommand(orgId, execution.Id, UserId: userId), default);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Empty(ai.StartedFromStart); // must not restart completed steps
    }

    [Fact]
    public async Task Retry_NonFailedExecution_ReturnsConflict()
    {
        var (orgId, userId) = Ids();
        var executions = new FakeRepository<Execution>();
        var execution = new Execution
        {
            OrganizationId = orgId, TriggeredBy = userId, Status = ExecutionStatuses.Completed,
        };
        await executions.AddAsync(execution);
        var handler = new RetryExecutionCommandHandler(
            executions, new FakePublisher(), new FakeIdempotency(), new FakeAiService(), new FakeAudit());

        var result = await handler.Handle(new RetryExecutionCommand(orgId, execution.Id, UserId: userId), default);
        Assert.False(result.IsSuccess);
        Assert.Equal("conflict", result.ErrorCode);
    }

    // ---------- tasks ----------

    [Fact]
    public async Task Tasks_CreatePatchAssign_ReopenRules()
    {
        var (orgId, userId) = Ids();
        var tasks = new FakeRepository<DomainTask>();
        var memberships = new FakeRepository<OrganizationMembership>();
        var assigneeId = Guid.NewGuid();
        await memberships.AddAsync(new OrganizationMembership
        {
            OrganizationId = orgId, UserId = assigneeId, Status = "Active",
        });
        var create = new CreateTaskCommandHandler(tasks, OrgRepo(orgId), new FakeIdempotency(), new FakeAudit());
        var created = await create.Handle(
            new CreateTaskCommand(orgId, new TaskCreateModel("Review draft", "Please review.", "high", null, null, null), UserId: userId), default);
        Assert.True(created.IsSuccess, created.ErrorMessage);
        Assert.Equal("open", created.Value!.Status);
        Assert.Equal("high", created.Value.Priority);
        Assert.Equal("system", new DomainTask { CreatedBy = Guid.Empty }.CreatedByName);

        var patch = new PatchTaskCommandHandler(tasks, new FakeAudit());
        var completed = await patch.Handle(
            new PatchTaskCommand(orgId, created.Value.Id, new TaskPatchModel(null, null, "completed", null, null), userId), default);
        Assert.True(completed.IsSuccess, completed.ErrorMessage);
        Assert.Equal("completed", completed.Value!.Status);
        Assert.NotNull(completed.Value.CompletedAt);

        // Completed task: no status change except re-open.
        var illegal = await patch.Handle(
            new PatchTaskCommand(orgId, created.Value.Id, new TaskPatchModel(null, null, "in_progress", null, null), userId), default);
        Assert.False(illegal.IsSuccess);
        Assert.Equal("conflict", illegal.ErrorCode);

        var reopened = await patch.Handle(
            new PatchTaskCommand(orgId, created.Value.Id, new TaskPatchModel(null, null, "open", null, null), userId), default);
        Assert.True(reopened.IsSuccess, reopened.ErrorMessage);
        Assert.Equal("open", reopened.Value!.Status);

        var assign = new AssignTaskCommandHandler(tasks, memberships, new FakeAudit());
        var assigned = await assign.Handle(
            new AssignTaskCommand(orgId, created.Value.Id, assigneeId, userId), default);
        Assert.True(assigned.IsSuccess, assigned.ErrorMessage);
        Assert.Equal(assigneeId.ToString(), assigned.Value!.AssigneeId);

        var notMember = await assign.Handle(
            new AssignTaskCommand(orgId, created.Value.Id, Guid.NewGuid(), userId), default);
        Assert.False(notMember.IsSuccess);
        Assert.Equal("not_found", notMember.ErrorCode);
    }
}
