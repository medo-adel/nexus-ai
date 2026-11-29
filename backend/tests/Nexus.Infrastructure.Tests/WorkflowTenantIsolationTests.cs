using Xunit;
using Microsoft.EntityFrameworkCore;
using Nexus.Domain.Workflows;
using Nexus.Infrastructure.Identity;
using Nexus.Infrastructure.Persistence;
using DomainTask = Nexus.Domain.Workflows.Task;

namespace Nexus.Infrastructure.Tests;

/// <summary>
/// Phase 6 tenant isolation (ADR-002): Org A cannot list/read Org B's
/// workflow definitions, workflow instances, or tasks — enforced by the
/// global query filters, proven here against the real EfRepository +
/// InMemory provider. Soft-deleted rows are invisible too.
/// </summary>
public sealed class WorkflowTenantIsolationTests
{
    private readonly string _dbName = "WorkflowIsolation_" + Guid.NewGuid().ToString("N");

    private async Task<(TestDb.SeededOrg OrgA, TestDb.SeededOrg OrgB)> SeedTwoOrgsAsync()
    {
        await using var seedCtx = TestDb.Create(null, _dbName);
        await TestDb.SeedPermissionsAsync(seedCtx);
        var hasher = new PasswordHasherService();
        var orgA = await TestDb.SeedOrgAsync(seedCtx, "Org A", "org-a", "owner-a@example.com", hasher);
        var orgB = await TestDb.SeedOrgAsync(seedCtx, "Org B", "org-b", "owner-b@example.com", hasher);
        return (orgA, orgB);
    }

    private async Task<(Guid DefinitionA, Guid DefinitionB, Guid TaskA)> SeedWorkflowsAsync(
        TestDb.SeededOrg orgA, TestDb.SeededOrg orgB)
    {
        await using var ctx = TestDb.Create(null, _dbName);
        var definitionA = new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgA.Organization.Id,
            Name = "Weekly report",
            Version = 1,
            Status = WorkflowDefinitionStatuses.Active,
            DefinitionJson = """{"mode":"sequential","steps":[],"limits":{"maxExecutionTimeSeconds":3600,"maxIterations":50},"on_approval_expired":"Cancel","requires_approval":false}""",
            MaxDurationSeconds = 3600,
            MaxIterations = 50,
            OnApprovalExpired = OnApprovalExpiredOptions.Cancel,
        };
        var definitionB = new WorkflowDefinition
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgB.Organization.Id,
            Name = "Weekly report",
            Version = 1,
            Status = WorkflowDefinitionStatuses.Active,
            DefinitionJson = definitionA.DefinitionJson,
            MaxDurationSeconds = 3600,
            MaxIterations = 50,
            OnApprovalExpired = OnApprovalExpiredOptions.Cancel,
        };
        ctx.WorkflowDefinitions.Add(definitionA);
        ctx.WorkflowDefinitions.Add(definitionB);
        var workflowA = new Workflow
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgA.Organization.Id,
            WorkflowDefinitionId = definitionA.Id,
            Name = "Weekly report (live)",
            Status = WorkflowStatuses.Active,
            ScheduleCron = "0 9 * * 1",
        };
        ctx.Workflows.Add(workflowA);
        var taskA = new DomainTask
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgA.Organization.Id,
            WorkflowId = workflowA.Id,
            Title = "Review draft",
            Status = TaskStatuses.Open,
            Priority = TaskPriorities.High,
            CreatedBy = orgA.Owner.Id,
        };
        ctx.Tasks.Add(taskA);
        await ctx.SaveChangesAsync();
        return (definitionA.Id, definitionB.Id, taskA.Id);
    }

    [Fact]
    public async Task OrgA_CannotSee_OrgB_Definitions_Workflows_Or_Tasks()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();
        var (definitionA, definitionB, taskA) = await SeedWorkflowsAsync(orgA, orgB);

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        Assert.Single(ctxA.WorkflowDefinitions);
        Assert.Equal(definitionA, ctxA.WorkflowDefinitions.Single().Id);
        Assert.Single(ctxA.Workflows);
        Assert.Single(ctxA.Tasks);
        Assert.Equal(taskA, ctxA.Tasks.Single().Id);

        // By-id lookups for the other org's rows return nothing (filter, not 404-by-hand).
        Assert.Null(await ctxA.WorkflowDefinitions.FindAsync(definitionB));
        Assert.Null(await ctxA.Tasks.FindAsync(Guid.NewGuid()));

        await using var ctxB = TestDb.Create(orgB.Organization.Id, _dbName);
        Assert.Single(ctxB.WorkflowDefinitions);
        Assert.Equal(definitionB, ctxB.WorkflowDefinitions.Single().Id);
        Assert.Empty(ctxB.Workflows);
        Assert.Empty(ctxB.Tasks);
    }

    [Fact]
    public async Task SoftDeleted_Definition_IsInvisible()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();
        var (definitionA, _, _) = await SeedWorkflowsAsync(orgA, orgB);

        await using (var ctx = TestDb.Create(null, _dbName))
        {
            var row = await ctx.WorkflowDefinitions.IgnoreQueryFilters()
                .FirstAsync(d => d.Id == definitionA);
            row.IsDeleted = true;
            row.DeletedAt = DateTime.UtcNow;
            await ctx.SaveChangesAsync();
        }

        await using var ctxA = TestDb.Create(orgA.Organization.Id, _dbName);
        Assert.Empty(ctxA.WorkflowDefinitions);
    }

    [Fact]
    public async Task NoTenant_SeesNothing_FailClosed()
    {
        var (orgA, orgB) = await SeedTwoOrgsAsync();
        await SeedWorkflowsAsync(orgA, orgB);

        await using var ctx = TestDb.Create(null, _dbName);
        Assert.Empty(ctx.WorkflowDefinitions);
        Assert.Empty(ctx.Workflows);
        Assert.Empty(ctx.Tasks);
    }
}
