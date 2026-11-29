using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexus.Domain.Workflows;
using WorkflowTask = Nexus.Domain.Workflows.Task;

namespace Nexus.Infrastructure.Persistence.Configurations;

/// <summary>WorkflowDefinition (docs/database/02-entities.md §7.1).</summary>
public sealed class WorkflowDefinitionConfiguration : IEntityTypeConfiguration<WorkflowDefinition>
{
    public void Configure(EntityTypeBuilder<WorkflowDefinition> b)
    {
        b.ToTable("WorkflowDefinitions");
        b.HasKey(d => d.Id);
        b.Property(d => d.OrganizationId).IsRequired();
        b.Property(d => d.Name).HasMaxLength(200).IsRequired();
        b.Property(d => d.Description).HasMaxLength(1000);
        b.Property(d => d.Version).IsRequired().HasDefaultValue(1);
        // DEVIATION from entities §7.1 (is_active bit): the contract (§8.1)
        // needs draft|active|archived; Status stores it, IsActive is derived.
        b.Property(d => d.Status).HasMaxLength(50).IsRequired().HasDefaultValue(WorkflowDefinitionStatuses.Draft);
        b.Property(d => d.DefinitionJson).HasColumnType("nvarchar(max)").IsRequired();
        b.Property(d => d.MaxDurationSeconds).IsRequired().HasDefaultValue(3600);
        b.Property(d => d.MaxIterations).IsRequired().HasDefaultValue(50);
        b.Property(d => d.OnApprovalExpired).HasMaxLength(50).IsRequired().HasDefaultValue(OnApprovalExpiredOptions.Cancel);
        b.Property(d => d.RequiresApproval).IsRequired().HasDefaultValue(false);
        b.Property(d => d.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(d => new { d.OrganizationId, d.Name, d.Version }).IsUnique();
        b.HasIndex(d => new { d.OrganizationId, d.Status, d.CreatedAt });
        b.HasCheckConstraint("CK_WorkflowDefinitions_Version", "[Version] > 0");
        b.HasCheckConstraint("CK_WorkflowDefinitions_MaxDuration", "[MaxDurationSeconds] > 0");
        b.HasCheckConstraint("CK_WorkflowDefinitions_MaxIterations", "[MaxIterations] > 0");
        b.HasCheckConstraint("CK_WorkflowDefinitions_Status", "[Status] IN ('Draft','Active','Archived')");
        b.HasCheckConstraint("CK_WorkflowDefinitions_OnApprovalExpired", "[OnApprovalExpired] IN ('Cancel','Pause')");
        b.HasMany(d => d.Instances).WithOne(w => w.Definition).HasForeignKey(w => w.WorkflowDefinitionId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>Workflow instance (docs/database/02-entities.md §7.2).</summary>
public sealed class WorkflowConfiguration : IEntityTypeConfiguration<Workflow>
{
    public void Configure(EntityTypeBuilder<Workflow> b)
    {
        b.ToTable("Workflows");
        b.HasKey(w => w.Id);
        b.Property(w => w.OrganizationId).IsRequired();
        b.Property(w => w.WorkflowDefinitionId).IsRequired();
        b.Property(w => w.Name).HasMaxLength(200).IsRequired();
        b.Property(w => w.Status).HasMaxLength(50).IsRequired().HasDefaultValue(WorkflowStatuses.Active);
        b.Property(w => w.ScheduleCron).HasMaxLength(100);
        b.Property(w => w.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(w => new { w.OrganizationId, w.WorkflowDefinitionId });
        b.HasIndex(w => new { w.OrganizationId, w.Status });
        b.HasCheckConstraint("CK_Workflows_Status", "[Status] IN ('Active','Paused','Disabled')");
        b.HasMany(w => w.Tasks).WithOne(t => t.Workflow).HasForeignKey(t => t.WorkflowId).OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>Task (docs/database/02-entities.md §8.1).</summary>
public sealed class TaskConfiguration : IEntityTypeConfiguration<WorkflowTask>
{
    public void Configure(EntityTypeBuilder<WorkflowTask> b)
    {
        b.ToTable("Tasks");
        b.HasKey(t => t.Id);
        b.Property(t => t.OrganizationId).IsRequired();
        b.Property(t => t.Title).HasMaxLength(300).IsRequired();
        b.Property(t => t.Description).HasColumnType("nvarchar(max)");
        b.Property(t => t.Status).HasMaxLength(50).IsRequired().HasDefaultValue(TaskStatuses.Open);
        b.Property(t => t.Priority).HasMaxLength(50).IsRequired().HasDefaultValue(TaskPriorities.Normal);
        b.Property(t => t.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(t => new { t.OrganizationId, t.Status, t.CreatedAt });
        b.HasIndex(t => new { t.OrganizationId, t.CreatedBy, t.CreatedAt });
        b.HasIndex(t => new { t.OrganizationId, t.AssignedTo, t.Status });
        b.HasCheckConstraint("CK_Tasks_Status", "[Status] IN ('Open','InProgress','WaitingApproval','Completed','Cancelled')");
        b.HasCheckConstraint("CK_Tasks_Priority", "[Priority] IN ('Low','Normal','High','Urgent')");
    }
}
