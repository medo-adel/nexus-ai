using Xunit;
using Nexus.Domain.Agents;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;

namespace Nexus.Domain.Tests;

/// <summary>Phase 4 domain tests: agent types, execution transitions, approval expiry, tool catalog.</summary>
public sealed class Phase4DomainTests
{
    [Fact]
    public void AgentTypes_HasExactlyNineTypes_AndRoundTripsContractNames()
    {
        Assert.Equal(9, AgentTypes.All.Count);
        Assert.Equal(AgentTypes.All.Count, AgentTypes.All.Distinct().Count());

        foreach (var type in AgentTypes.All)
        {
            var contract = AgentTypes.ToContractName(type);
            Assert.Equal(type, AgentTypes.FromContractName(contract));
        }

        Assert.Equal("supervisor", AgentTypes.ToContractName(AgentTypes.Supervisor));
        Assert.Equal("research", AgentTypes.ToContractName(AgentTypes.Research));
        Assert.Null(AgentTypes.FromContractName("not-an-agent"));
    }

    [Fact]
    public void Execution_TransitionsFollowTheContractMap()
    {
        var execution = new Execution();

        Assert.Equal(ExecutionStatuses.Pending, execution.Status);
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Running));
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.WaitingApproval));
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Running));
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Completed));

        // Terminal: nothing moves afterwards.
        Assert.False(execution.TryTransitionTo(ExecutionStatuses.Running));
        Assert.False(execution.TryTransitionTo(ExecutionStatuses.Failed));
        Assert.Equal(ExecutionStatuses.Completed, execution.Status);
        Assert.NotNull(execution.CompletedAt);
    }

    [Fact]
    public void Execution_FailedCanBeRetried_ButCancelledIsTerminal()
    {
        var execution = new Execution();
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Running));
        Assert.True(execution.MarkFailed("tool_failed", "Web search failed."));
        Assert.Equal("tool_failed", execution.ErrorCode);

        // Retry: Failed -> Pending (queued).
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Pending));

        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Cancelled));
        Assert.False(execution.TryTransitionTo(ExecutionStatuses.Pending));
        Assert.False(execution.TryTransitionTo(ExecutionStatuses.Running));
    }

    [Fact]
    public void Execution_PauseResumeCycle_Works_AndWaitingApprovalCannotBePaused()
    {
        var execution = new Execution();
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Running));
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Paused));
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Running));
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.WaitingApproval));

        // WaitingApproval -> Paused is NOT a legal transition.
        Assert.False(execution.TryTransitionTo(ExecutionStatuses.Paused));
        Assert.True(execution.TryTransitionTo(ExecutionStatuses.Running));
    }

    [Fact]
    public void Execution_ApplyTokenUsage_SetsAbsoluteValues_Idempotently()
    {
        var execution = new Execution();
        execution.ApplyTokenUsage(100, 50);
        Assert.Equal(150, execution.TotalTokens);
        execution.ApplyTokenUsage(100, 50);
        Assert.Equal(150, execution.TotalTokens);
        execution.ApplyTokenUsage(200, 50);
        Assert.Equal(250, execution.TotalTokens);
    }

    [Fact]
    public void Approval_Expiry_Is24Hours_AndDecidedApprovalsNeverExpire()
    {
        var approval = new Approval
        {
            ExpiresAt = DateTime.UtcNow.AddHours(Approval.ExpiryHours),
        };
        Assert.Equal(24, Approval.ExpiryHours);
        Assert.False(approval.IsExpired(DateTime.UtcNow));
        Assert.True(approval.IsExpired(DateTime.UtcNow.AddHours(25)));

        approval.Status = ApprovalStatuses.Approved;
        Assert.False(approval.IsExpired(DateTime.UtcNow.AddHours(25)));
    }

    [Fact]
    public void Approval_RequestedBy_RendersSystem_WhenNoUser()
    {
        Assert.Equal("system", new Approval().RequestedBy);
        var userId = Guid.NewGuid();
        Assert.Equal(userId.ToString(), new Approval { RequestedByUserId = userId }.RequestedBy);
    }

    [Fact]
    public void ToolCodes_FirstThreeTools_EmailRequiresApproval()
    {
        Assert.Equal(3, ToolCodes.All.Count);
        Assert.Contains(ToolCodes.WebSearch, ToolCodes.All);
        Assert.Contains(ToolCodes.Email, ToolCodes.All);
        Assert.Contains(ToolCodes.DatabaseReadonly, ToolCodes.All);

        Assert.True(ToolCodes.RequiresApproval(ToolCodes.Email));
        Assert.False(ToolCodes.RequiresApproval(ToolCodes.WebSearch));
        Assert.False(ToolCodes.RequiresApproval(ToolCodes.DatabaseReadonly));
        Assert.True(ToolCodes.IsReadOnly(ToolCodes.DatabaseReadonly));
        Assert.False(ToolCodes.IsReadOnly(ToolCodes.Email));
    }
}
