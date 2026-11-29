using Xunit;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;
using Nexus.Domain.Workflows;

namespace Nexus.Domain.Tests;

/// <summary>Phase 6 domain tests: workflow structure validation, status/version rules, task transitions, approval quorum math.</summary>
public sealed class WorkflowDomainTests
{
    private static WorkflowStepModel Step(
        string id,
        string agentType = "Research",
        string[]? dependsOn = null,
        bool requiresTwoApprovals = false,
        string approvalKind = "standard") => new(
            id, "Step " + id, null, agentType, dependsOn ?? Array.Empty<string>(),
            null, false, requiresTwoApprovals, approvalKind, null, 0, null);

    private static WorkflowDefinitionModel Definition(
        string mode = "sequential",
        params WorkflowStepModel[] steps) => new(
            "Weekly report", mode, steps, 3600, 50, "Cancel", false);

    [Fact]
    public void Validate_AcceptsSequentialChain()
    {
        var errors = WorkflowStructure.Validate(Definition(
            "sequential",
            Step("step-1"),
            Step("step-2", dependsOn: new[] { "step-1" }),
            Step("step-3", dependsOn: new[] { "step-2" })));
        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_AcceptsParallelDag_AndConditional()
    {
        var errors = WorkflowStructure.Validate(Definition(
            "parallel",
            Step("step-1"),
            Step("step-2"),
            Step("step-3", dependsOn: new[] { "step-1", "step-2" })));
        Assert.Empty(errors);

        var conditional = Definition(
            "conditional",
            Step("step-1"),
            Step("step-2", dependsOn: new[] { "step-1" }));
        Assert.Empty(WorkflowStructure.Validate(conditional));
    }

    [Fact]
    public void Validate_RejectsDependencyCycle()
    {
        var errors = WorkflowStructure.Validate(Definition(
            "parallel",
            Step("step-1", dependsOn: new[] { "step-2" }),
            Step("step-2", dependsOn: new[] { "step-1" })));
        Assert.Contains(errors, e => e.Code == "dependency_cycle");
    }

    [Fact]
    public void Validate_RejectsUnknownDependency()
    {
        var errors = WorkflowStructure.Validate(Definition(
            "parallel",
            Step("step-1", dependsOn: new[] { "no-such-step" })));
        Assert.Contains(errors, e => e.Code == "unknown_dependency");
    }

    [Fact]
    public void Validate_RejectsSequentialModeMismatch()
    {
        var errors = WorkflowStructure.Validate(Definition(
            "sequential",
            Step("step-1"),
            Step("step-2"))); // step-2 does not depend on step-1: not a chain
        Assert.Contains(errors, e => e.Code == "mode_mismatch");
    }

    [Fact]
    public void Validate_RejectsDuplicateStepId_AndUnknownAgent_AndEmpty()
    {
        var errors = WorkflowStructure.Validate(Definition(
            "parallel", Step("step-1"), Step("step-1")));
        Assert.Contains(errors, e => e.Code == "duplicate_step_id");

        var unknownAgent = WorkflowStructure.Validate(Definition(
            "parallel", Step("step-1", agentType: "Wizard")));
        Assert.Contains(unknownAgent, e => e.Code == "unknown_agent");

        var empty = WorkflowStructure.Validate(Definition("parallel"));
        Assert.Contains(empty, e => e.Code == "empty_workflow");
    }

    [Fact]
    public void Validate_RejectsTwoApproversWithoutFinancialOrDeleteKind()
    {
        var errors = WorkflowStructure.Validate(Definition(
            "parallel",
            Step("step-1", requiresTwoApprovals: true, approvalKind: "standard")));
        Assert.Contains(errors, e => e.Code == "invalid_step");

        var ok = WorkflowStructure.Validate(Definition(
            "parallel",
            Step("step-1", requiresTwoApprovals: true, approvalKind: "financial")));
        Assert.Empty(ok);
    }

    [Fact]
    public void TopologicalOrder_OrdersDependenciesFirst()
    {
        var order = WorkflowStructure.TopologicalOrder(new[]
        {
            Step("step-3", dependsOn: new[] { "step-1", "step-2" }),
            Step("step-1"),
            Step("step-2", dependsOn: new[] { "step-1" }),
        });
        Assert.Equal(new[] { "step-1", "step-2", "step-3" }, order);
    }

    [Fact]
    public void WorkflowDefinition_IsActive_DerivesFromStatus()
    {
        var definition = new WorkflowDefinition { Status = WorkflowDefinitionStatuses.Active };
        Assert.True(definition.IsActive);
        definition.Status = WorkflowDefinitionStatuses.Draft;
        Assert.False(definition.IsActive);
        definition.Status = WorkflowDefinitionStatuses.Archived;
        Assert.False(definition.IsActive);
    }

    [Fact]
    public void Task_Transitions_EnforceReopenRule()
    {
        var task = new Nexus.Domain.Workflows.Task { Status = TaskStatuses.Open };
        Assert.True(task.TryTransitionTo(TaskStatuses.InProgress));
        Assert.True(task.TryTransitionTo(TaskStatuses.Completed));
        Assert.False(task.TryTransitionTo(TaskStatuses.InProgress)); // completed: only re-open
        Assert.True(task.TryTransitionTo(TaskStatuses.Open));
        Assert.True(task.TryTransitionTo(TaskStatuses.Cancelled));
        Assert.False(task.TryTransitionTo(TaskStatuses.Open)); // cancelled: terminal
    }

    [Fact]
    public void Task_CompletedAt_IsSetOnCompletion_AndClearedOnReopen()
    {
        var task = new Nexus.Domain.Workflows.Task { Status = TaskStatuses.Open };
        Assert.True(task.TryTransitionTo(TaskStatuses.Completed));
        Assert.NotNull(task.CompletedAt);
        Assert.True(task.TryTransitionTo(TaskStatuses.Open));
        Assert.Null(task.CompletedAt);
    }

    [Fact]
    public void Approval_QuorumMath_SingleVsTwoApprovers()
    {
        var single = new Approval { RequiredApprovals = 1, ApprovalsReceived = 0 };
        Assert.False(single.HasQuorum);
        single.ApprovalsReceived = 1;
        Assert.True(single.HasQuorum);

        var two = new Approval { RequiredApprovals = 2, ApprovalsReceived = 1 };
        Assert.False(two.HasQuorum); // one approval is NOT enough
        two.ApprovalsReceived = 2;
        Assert.True(two.HasQuorum);
    }

    [Fact]
    public void ApprovalKinds_FinancialAndDeleteRequireTwo()
    {
        Assert.True(ApprovalKinds.RequiresTwoApprovers("financial"));
        Assert.True(ApprovalKinds.RequiresTwoApprovers("delete"));
        Assert.False(ApprovalKinds.RequiresTwoApprovers("standard"));
    }

    [Fact]
    public void Execution_WaitingApproval_CanPause_ForPauseExpiry()
    {
        var execution = new Execution { Status = ExecutionStatuses.WaitingApproval };
        Assert.True(execution.CanTransitionTo(ExecutionStatuses.Paused));
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Paused));
        Assert.Equal(ExecutionStatuses.Paused, execution.Status);
    }

    [Fact]
    public void Task_CreatedByName_RendersSystem_WhenEmpty()
    {
        var system = new Nexus.Domain.Workflows.Task { CreatedBy = Guid.Empty };
        Assert.Equal("system", system.CreatedByName);
        var userId = Guid.NewGuid();
        var userTask = new Nexus.Domain.Workflows.Task { CreatedBy = userId };
        Assert.Equal(userId.ToString(), userTask.CreatedByName);
    }
}
