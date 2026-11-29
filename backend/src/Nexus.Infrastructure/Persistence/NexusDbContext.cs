using Microsoft.EntityFrameworkCore;
using Nexus.Application.Common.Interfaces;
using Nexus.Domain.Agents;
using Nexus.Domain.Approvals;
using Nexus.Domain.Authorization;
using Nexus.Domain.Executions;
using Nexus.Domain.Identity;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Memory;
using Nexus.Domain.Messaging;
using Nexus.Domain.Monitoring;
using Nexus.Domain.Organizations;
using Nexus.Domain.Workflows;
using Nexus.Infrastructure.Persistence.Configurations;
using WorkflowTask = Nexus.Domain.Workflows.Task;

namespace Nexus.Infrastructure.Persistence;

/// <summary>
/// EF Core DbContext (docs/database/01-erd.md §5, ADR-002).
/// Shared database, shared schema. Every tenant-owned entity carries
/// OrganizationId and a global query filter bound to the current tenant
/// resolved from the JWT claims. The filter FAILS CLOSED: with no tenant
/// (anonymous / design-time context) the tenant id is Guid.Empty, which
/// matches no real organization — an unauthenticated query returns nothing.
///
/// Table/column naming: Phase 1 docs disagree (ERD uses snake_case, the
/// folder-structure doc §4 uses PascalCase). Per the Phase 3 brief the
/// mapping is PascalCase throughout (tables Organizations, Users, ...;
/// columns OrganizationId, CreatedAtUtc, ...) — see docs/handover/phase3.md.
/// </summary>
public sealed class NexusDbContext : DbContext
{
    private readonly Guid _tenantId;

    public NexusDbContext(DbContextOptions<NexusDbContext> options, ICurrentTenant currentTenant)
        : base(options)
    {
        // Fail closed: no tenant => Guid.Empty matches no organization.
        _tenantId = currentTenant.OrganizationId ?? Guid.Empty;
    }

    /// <summary>Design-time / migration constructor (no tenant: filters match nothing).</summary>
    public NexusDbContext(DbContextOptions<NexusDbContext> options)
        : base(options)
    {
        _tenantId = Guid.Empty;
    }

    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<User> Users => Set<User>();
    public DbSet<OrganizationMembership> OrganizationMemberships => Set<OrganizationMembership>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<AgentConfig> AgentConfigs => Set<AgentConfig>();
    public DbSet<Tool> Tools => Set<Tool>();
    public DbSet<ToolPermission> ToolPermissions => Set<ToolPermission>();
    public DbSet<OrganizationToolSetting> OrganizationToolSettings => Set<OrganizationToolSetting>();
    public DbSet<Execution> Executions => Set<Execution>();
    public DbSet<ExecutionStep> ExecutionSteps => Set<ExecutionStep>();
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<ApprovalHistory> ApprovalHistory => Set<ApprovalHistory>();
    public DbSet<WorkflowDefinition> WorkflowDefinitions => Set<WorkflowDefinition>();
    public DbSet<Workflow> Workflows => Set<Workflow>();
    public DbSet<WorkflowTask> Tasks => Set<WorkflowTask>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<KnowledgeDocument> KnowledgeDocuments => Set<KnowledgeDocument>();
    public DbSet<KnowledgeChunk> KnowledgeChunks => Set<KnowledgeChunk>();
    public DbSet<Memory> Memories => Set<Memory>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMessage> ConversationMessages => Set<ConversationMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new OrganizationConfiguration());
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new OrganizationMembershipConfiguration());
        modelBuilder.ApplyConfiguration(new RoleConfiguration());
        modelBuilder.ApplyConfiguration(new PermissionConfiguration());
        modelBuilder.ApplyConfiguration(new RolePermissionConfiguration());
        modelBuilder.ApplyConfiguration(new UserRoleConfiguration());
        modelBuilder.ApplyConfiguration(new RefreshTokenConfiguration());
        modelBuilder.ApplyConfiguration(new PasswordResetTokenConfiguration());
        modelBuilder.ApplyConfiguration(new AuditLogConfiguration());
        modelBuilder.ApplyConfiguration(new AgentConfiguration());
        modelBuilder.ApplyConfiguration(new AgentConfigConfiguration());
        modelBuilder.ApplyConfiguration(new ToolConfiguration());
        modelBuilder.ApplyConfiguration(new ToolPermissionConfiguration());
        modelBuilder.ApplyConfiguration(new OrganizationToolSettingConfiguration());
        modelBuilder.ApplyConfiguration(new ExecutionConfiguration());
        modelBuilder.ApplyConfiguration(new ExecutionStepConfiguration());
        modelBuilder.ApplyConfiguration(new ApprovalConfiguration());
        modelBuilder.ApplyConfiguration(new ApprovalHistoryConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowDefinitionConfiguration());
        modelBuilder.ApplyConfiguration(new WorkflowConfiguration());
        modelBuilder.ApplyConfiguration(new TaskConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new KnowledgeDocumentConfiguration());
        modelBuilder.ApplyConfiguration(new KnowledgeChunkConfiguration());
        modelBuilder.ApplyConfiguration(new MemoryConfiguration());
        modelBuilder.ApplyConfiguration(new ConversationConfiguration());
        modelBuilder.ApplyConfiguration(new ConversationMessageConfiguration());

        // ---- Global query filters (ADR-002 rule 3) ----
        // Tenant filter + soft-delete filter on every tenant entity.
        // Organizations: the row's own Id IS the tenant key.
        modelBuilder.Entity<Organization>().HasQueryFilter(o => o.Id == _tenantId && !o.IsDeleted);
        modelBuilder.Entity<OrganizationMembership>().HasQueryFilter(m => m.OrganizationId == _tenantId && !m.IsDeleted);
        modelBuilder.Entity<Role>().HasQueryFilter(r => r.OrganizationId == _tenantId && !r.IsDeleted);
        modelBuilder.Entity<UserRole>().HasQueryFilter(ur => ur.OrganizationId == _tenantId && !ur.IsDeleted);
        modelBuilder.Entity<AuditLog>().HasQueryFilter(a => a.OrganizationId == _tenantId);
        modelBuilder.Entity<Agent>().HasQueryFilter(a => a.OrganizationId == _tenantId && !a.IsDeleted);
        modelBuilder.Entity<AgentConfig>().HasQueryFilter(c => c.OrganizationId == _tenantId);
        modelBuilder.Entity<ToolPermission>().HasQueryFilter(tp => tp.OrganizationId == _tenantId && !tp.IsDeleted);
        modelBuilder.Entity<OrganizationToolSetting>().HasQueryFilter(s => s.OrganizationId == _tenantId && !s.IsDeleted);
        modelBuilder.Entity<Execution>().HasQueryFilter(e => e.OrganizationId == _tenantId && !e.IsDeleted);
        modelBuilder.Entity<ExecutionStep>().HasQueryFilter(s => s.OrganizationId == _tenantId);
        modelBuilder.Entity<Approval>().HasQueryFilter(a => a.OrganizationId == _tenantId && !a.IsDeleted);
        modelBuilder.Entity<ApprovalHistory>().HasQueryFilter(h => h.OrganizationId == _tenantId);
        modelBuilder.Entity<WorkflowDefinition>().HasQueryFilter(d => d.OrganizationId == _tenantId && !d.IsDeleted);
        modelBuilder.Entity<Workflow>().HasQueryFilter(w => w.OrganizationId == _tenantId && !w.IsDeleted);
        modelBuilder.Entity<WorkflowTask>().HasQueryFilter(t => t.OrganizationId == _tenantId && !t.IsDeleted);
        modelBuilder.Entity<KnowledgeDocument>().HasQueryFilter(d => d.OrganizationId == _tenantId && !d.IsDeleted);
        modelBuilder.Entity<KnowledgeChunk>().HasQueryFilter(c => c.OrganizationId == _tenantId);
        modelBuilder.Entity<Memory>().HasQueryFilter(m => m.OrganizationId == _tenantId && !m.IsDeleted);
        modelBuilder.Entity<Conversation>().HasQueryFilter(c => c.OrganizationId == _tenantId && !c.IsDeleted);
        modelBuilder.Entity<ConversationMessage>().HasQueryFilter(m => m.OrganizationId == _tenantId);

        // Global identity: no OrganizationId, only the soft-delete filter.
        modelBuilder.Entity<User>().HasQueryFilter(u => !u.IsDeleted);
        // Refresh tokens / reset tokens are user-scoped: soft-delete filter only.
        modelBuilder.Entity<RefreshToken>().HasQueryFilter(t => !t.IsDeleted);
        modelBuilder.Entity<PasswordResetToken>().HasQueryFilter(t => !t.IsDeleted);

        // Permission is the global seed catalog: no filter, no soft delete.
        // RolePermission inherits tenancy from Roles — it has no OrganizationId
        // column, so it carries NO global filter by design (docs/database/
        // 02-entities.md §5.6); every query must join through Roles.
    }
}
