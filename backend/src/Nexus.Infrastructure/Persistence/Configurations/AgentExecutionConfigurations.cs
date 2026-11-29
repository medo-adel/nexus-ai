using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexus.Domain.Agents;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;
using Nexus.Domain.Messaging;

namespace Nexus.Infrastructure.Persistence.Configurations;

/// <summary>Agent (docs/database/02-entities.md §6.1). One row per (org, agent_type) while active.</summary>
public sealed class AgentConfiguration : IEntityTypeConfiguration<Agent>
{
    public void Configure(EntityTypeBuilder<Agent> b)
    {
        b.ToTable("Agents");
        b.HasKey(a => a.Id);
        b.Property(a => a.OrganizationId).IsRequired();
        b.Property(a => a.AgentType).HasMaxLength(50).IsRequired();
        b.Property(a => a.Name).HasMaxLength(100).IsRequired();
        b.Property(a => a.Description).HasMaxLength(1000);
        b.Property(a => a.Status).HasMaxLength(50).IsRequired().HasDefaultValue(AgentStatuses.Active);
        b.Property(a => a.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(a => new { a.OrganizationId, a.AgentType }).IsUnique().HasFilter("[IsDeleted] = 0");
        b.HasIndex(a => new { a.OrganizationId, a.Status });
        b.HasOne(a => a.CurrentConfig).WithMany().HasForeignKey(a => a.CurrentConfigId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(a => a.Configs).WithOne(c => c.Agent).HasForeignKey(c => c.AgentId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(a => a.ToolPermissions).WithOne(tp => tp.Agent).HasForeignKey(tp => tp.AgentId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>AgentConfig (docs/database/02-entities.md §6.2). Immutable, versioned, one active per agent.</summary>
public sealed class AgentConfigConfiguration : IEntityTypeConfiguration<AgentConfig>
{
    public void Configure(EntityTypeBuilder<AgentConfig> b)
    {
        b.ToTable("AgentConfigs");
        b.HasKey(c => c.Id);
        b.Property(c => c.OrganizationId).IsRequired();
        b.Property(c => c.AgentId).IsRequired();
        b.Property(c => c.Version).IsRequired();
        b.Property(c => c.IsActive).HasDefaultValue(false).IsRequired();
        b.Property(c => c.LlmProvider).HasMaxLength(50).IsRequired().HasDefaultValue("Ollama");
        b.Property(c => c.LlmModel).HasMaxLength(100).IsRequired().HasDefaultValue("qwen2.5-coder:7b");
        b.Property(c => c.EmbeddingModel).HasMaxLength(100).IsRequired().HasDefaultValue("nomic-embed-text:latest");
        b.Property(c => c.SystemInstructions).HasColumnType("nvarchar(max)").IsRequired();
        b.Property(c => c.Temperature).HasColumnType("decimal(10,4)").IsRequired().HasDefaultValue(0.2m);
        b.Property(c => c.MaxTokensPerCall).IsRequired().HasDefaultValue(4096);
        b.Property(c => c.TokenBudgetPerExecution).IsRequired().HasDefaultValue(50000);
        b.Property(c => c.TimeoutSeconds).IsRequired().HasDefaultValue(300);
        b.Property(c => c.MaxRetries).IsRequired().HasDefaultValue(2);
        b.Property(c => c.MemoryConfigJson).HasColumnType("nvarchar(max)");
        b.Property(c => c.StructuredOutputSchemaJson).HasColumnType("nvarchar(max)");
        b.Property(c => c.CredentialReference).HasMaxLength(200);
        b.Property(c => c.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(c => new { c.AgentId, c.Version }).IsUnique();
        b.HasIndex(c => c.AgentId).IsUnique().HasFilter("[IsActive] = 1");
        b.HasIndex(c => new { c.OrganizationId, c.AgentId, c.CreatedAt });
        b.HasCheckConstraint("CK_AgentConfigs_Temperature", "[Temperature] BETWEEN 0 AND 2");
        b.HasCheckConstraint("CK_AgentConfigs_MaxTokensPerCall", "[MaxTokensPerCall] > 0");
        b.HasCheckConstraint("CK_AgentConfigs_TokenBudget", "[TokenBudgetPerExecution] > 0");
        b.HasCheckConstraint("CK_AgentConfigs_Timeout", "[TimeoutSeconds] > 0");
        b.HasCheckConstraint("CK_AgentConfigs_MaxRetries", "[MaxRetries] BETWEEN 0 AND 5");
        b.HasCheckConstraint("CK_AgentConfigs_Version", "[Version] > 0");
    }
}

/// <summary>Tool (docs/database/02-entities.md §6.3). Global seed catalog.</summary>
public sealed class ToolConfiguration : IEntityTypeConfiguration<Tool>
{
    public void Configure(EntityTypeBuilder<Tool> b)
    {
        b.ToTable("Tools");
        b.HasKey(t => t.Id);
        b.Property(t => t.Code).HasMaxLength(100).IsRequired();
        b.Property(t => t.Name).HasMaxLength(200).IsRequired();
        b.Property(t => t.Description).HasMaxLength(1000);
        b.Property(t => t.Category).HasMaxLength(50).IsRequired();
        b.Property(t => t.IsReadOnly).HasDefaultValue(true).IsRequired();
        b.Property(t => t.RequiresApproval).HasDefaultValue(false).IsRequired();
        b.Property(t => t.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(t => t.Code).IsUnique();
        b.HasIndex(t => new { t.Category, t.Code });
    }
}

/// <summary>ToolPermission (docs/database/02-entities.md §6.4).</summary>
public sealed class ToolPermissionConfiguration : IEntityTypeConfiguration<ToolPermission>
{
    public void Configure(EntityTypeBuilder<ToolPermission> b)
    {
        b.ToTable("ToolPermissions");
        b.HasKey(tp => tp.Id);
        b.Property(tp => tp.OrganizationId).IsRequired();
        b.Property(tp => tp.AgentId).IsRequired();
        b.Property(tp => tp.ToolId).IsRequired();
        b.Property(tp => tp.IsAllowed).HasDefaultValue(true).IsRequired();
        b.Property(tp => tp.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(tp => new { tp.OrganizationId, tp.AgentId, tp.ToolId }).IsUnique().HasFilter("[IsDeleted] = 0");
        b.HasIndex(tp => new { tp.OrganizationId, tp.AgentId });
        b.HasOne<Tool>().WithMany().HasForeignKey(tp => tp.ToolId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>OrganizationToolSetting (contract §7.3; additive table, see entity docstring).</summary>
public sealed class OrganizationToolSettingConfiguration : IEntityTypeConfiguration<OrganizationToolSetting>
{
    public void Configure(EntityTypeBuilder<OrganizationToolSetting> b)
    {
        b.ToTable("OrganizationToolSettings");
        b.HasKey(s => s.Id);
        b.Property(s => s.OrganizationId).IsRequired();
        b.Property(s => s.ToolCode).HasMaxLength(100).IsRequired();
        b.Property(s => s.IsEnabled).HasDefaultValue(true).IsRequired();
        b.Property(s => s.ConfigJson).HasColumnType("nvarchar(max)");
        b.Property(s => s.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(s => new { s.OrganizationId, s.ToolCode }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}

/// <summary>Execution (docs/database/02-entities.md §8.2).</summary>
public sealed class ExecutionConfiguration : IEntityTypeConfiguration<Execution>
{
    public void Configure(EntityTypeBuilder<Execution> b)
    {
        b.ToTable("Executions");
        b.HasKey(e => e.Id);
        b.Property(e => e.OrganizationId).IsRequired();
        b.Property(e => e.TriggerType).HasMaxLength(50).IsRequired().HasDefaultValue("Manual");
        b.Property(e => e.ClientRequestId).HasMaxLength(100);
        b.Property(e => e.Status).HasMaxLength(50).IsRequired().HasDefaultValue(ExecutionStatuses.Pending);
        b.Property(e => e.CurrentAgentType).HasMaxLength(50);
        b.Property(e => e.CurrentStep).HasMaxLength(200);
        b.Property(e => e.InputJson).HasColumnType("nvarchar(max)");
        b.Property(e => e.OutputJson).HasColumnType("nvarchar(max)");
        b.Property(e => e.CostEstimate).HasColumnType("decimal(18,4)").HasDefaultValue(0m);
        b.Property(e => e.Currency).HasColumnType("char(3)").IsRequired().HasDefaultValue("USD");
        b.Property(e => e.ErrorCode).HasMaxLength(100);
        b.Property(e => e.ErrorMessage).HasColumnType("nvarchar(max)");
        b.Property(e => e.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(e => new { e.OrganizationId, e.Status, e.CreatedAt });
        b.HasIndex(e => new { e.OrganizationId, e.WorkflowId, e.CreatedAt });
        b.HasIndex(e => new { e.OrganizationId, e.TaskId, e.CreatedAt });
        b.HasIndex(e => new { e.OrganizationId, e.TriggeredBy, e.CreatedAt });
        b.HasIndex(e => new { e.OrganizationId, e.ClientRequestId }).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
        b.HasIndex(e => new { e.OrganizationId, e.CurrentAgentId, e.Status });
        b.HasMany(e => e.Steps).WithOne(s => s.Execution).HasForeignKey(s => s.ExecutionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Agent>().WithMany().HasForeignKey(e => e.CurrentAgentId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>ExecutionStep (docs/database/02-entities.md §8.3). Append-only.</summary>
public sealed class ExecutionStepConfiguration : IEntityTypeConfiguration<ExecutionStep>
{
    public void Configure(EntityTypeBuilder<ExecutionStep> b)
    {
        b.ToTable("ExecutionSteps");
        b.HasKey(s => s.Id);
        b.Property(s => s.OrganizationId).IsRequired();
        b.Property(s => s.ExecutionId).IsRequired();
        b.Property(s => s.StepOrder).IsRequired();
        b.Property(s => s.AgentType).HasMaxLength(50);
        b.Property(s => s.StepType).HasMaxLength(50).IsRequired();
        b.Property(s => s.ToolCode).HasMaxLength(100);
        b.Property(s => s.Status).HasMaxLength(50).IsRequired().HasDefaultValue(ExecutionStepStatuses.Pending);
        b.Property(s => s.InputJson).HasColumnType("nvarchar(max)");
        b.Property(s => s.OutputJson).HasColumnType("nvarchar(max)");
        b.Property(s => s.ErrorCode).HasMaxLength(100);
        b.Property(s => s.ErrorMessage).HasColumnType("nvarchar(max)");
        b.Property(s => s.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(s => new { s.ExecutionId, s.StepOrder }).IsUnique();
        b.HasIndex(s => new { s.ExecutionId, s.StepKey }).IsUnique().HasFilter("[StepKey] IS NOT NULL");
        b.HasIndex(s => new { s.ExecutionId, s.CreatedAt });
        b.HasIndex(s => new { s.OrganizationId, s.AgentId, s.CreatedAt });
        b.HasIndex(s => new { s.OrganizationId, s.Status, s.CreatedAt });
        b.HasOne<Agent>().WithMany().HasForeignKey(s => s.AgentId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<AgentConfig>().WithMany().HasForeignKey(s => s.AgentConfigId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>Approval (docs/database/02-entities.md §10.1).</summary>
public sealed class ApprovalConfiguration : IEntityTypeConfiguration<Approval>
{
    public void Configure(EntityTypeBuilder<Approval> b)
    {
        b.ToTable("Approvals");
        b.HasKey(a => a.Id);
        b.Property(a => a.OrganizationId).IsRequired();
        b.Property(a => a.ExecutionId).IsRequired();
        b.Property(a => a.StepId).HasMaxLength(200);
        b.Property(a => a.StepName).HasMaxLength(300);
        b.Property(a => a.AgentType).HasMaxLength(50);
        b.Property(a => a.Title).HasMaxLength(300).IsRequired();
        b.Property(a => a.Summary).HasColumnType("nvarchar(max)").IsRequired();
        b.Property(a => a.ProposedActionJson).HasColumnType("nvarchar(max)");
        b.Property(a => a.Status).HasMaxLength(50).IsRequired().HasDefaultValue(ApprovalStatuses.Pending);
        b.Property(a => a.AssignedApproverRole).HasMaxLength(50).IsRequired().HasDefaultValue("Admin");
        // Phase 6: two-approver rule (1 = default, 2 = financial/delete).
        b.Property(a => a.RequiredApprovals).IsRequired().HasDefaultValue(1);
        b.Property(a => a.ApprovalsReceived).IsRequired().HasDefaultValue(0);
        b.Property(a => a.ApprovalKind).HasMaxLength(50).IsRequired().HasDefaultValue(ApprovalKinds.Standard);
        b.HasCheckConstraint("CK_Approvals_RequiredApprovals", "[RequiredApprovals] BETWEEN 1 AND 2");
        b.HasCheckConstraint("CK_Approvals_ApprovalsReceived", "[ApprovalsReceived] >= 0 AND [ApprovalsReceived] <= [RequiredApprovals]");
        b.HasCheckConstraint("CK_Approvals_ApprovalKind", "[ApprovalKind] IN ('standard','financial','delete')");
        b.Property(a => a.Decision).HasMaxLength(50);
        b.Property(a => a.DecisionComment).HasColumnType("nvarchar(max)");
        b.Property(a => a.RequestedModification).HasColumnType("nvarchar(max)");
        b.Property(a => a.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(a => new { a.OrganizationId, a.Status, a.ExpiresAt });
        b.HasIndex(a => new { a.OrganizationId, a.ExecutionId });
        b.HasIndex(a => a.ExpiresAt).HasFilter("[Status] = 'Pending'");
        b.HasIndex(a => new { a.OrganizationId, a.DecidedBy, a.DecidedAt });
        b.HasOne<Execution>().WithMany().HasForeignKey(a => a.ExecutionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Agent>().WithMany().HasForeignKey(a => a.RequestedAgentId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>ApprovalHistory (docs/database/02-entities.md §10.2). Append-only.</summary>
public sealed class ApprovalHistoryConfiguration : IEntityTypeConfiguration<ApprovalHistory>
{
    public void Configure(EntityTypeBuilder<ApprovalHistory> b)
    {
        b.ToTable("ApprovalHistory");
        b.HasKey(h => h.Id);
        b.Property(h => h.OrganizationId).IsRequired();
        b.Property(h => h.ApprovalId).IsRequired();
        b.Property(h => h.Action).HasMaxLength(50).IsRequired();
        b.Property(h => h.Comment).HasColumnType("nvarchar(max)");
        b.Property(h => h.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(h => new { h.ApprovalId, h.CreatedAt });
        b.HasIndex(h => new { h.OrganizationId, h.CreatedAt });
    }
}

/// <summary>OutboxMessage (messaging contracts §7.2). No tenant filter by design.</summary>
public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> b)
    {
        b.ToTable("OutboxMessages");
        b.HasKey(m => m.Id);
        b.Property(m => m.RoutingKey).HasMaxLength(200).IsRequired();
        b.Property(m => m.Exchange).HasMaxLength(100).IsRequired();
        b.Property(m => m.PayloadJson).HasColumnType("nvarchar(max)").IsRequired();
        b.Property(m => m.Status).HasMaxLength(50).IsRequired().HasDefaultValue(OutboxStatuses.Pending);
        b.Property(m => m.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(m => new { m.Status, m.CreatedAt });
    }
}
