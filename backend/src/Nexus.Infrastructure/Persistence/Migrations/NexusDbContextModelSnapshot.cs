using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Nexus.Infrastructure.Persistence;

#nullable disable

namespace Nexus.Infrastructure.Persistence.Migrations;

/// <summary>
/// HAND-WRITTEN snapshot for the initial migration (same caveat as
/// 20261129_InitialIdentity.cs: this VM has no .NET SDK). It mirrors the
/// OnModelCreating configuration + query filters. Verify on Mohamed's device
/// with `dotnet ef migrations add <name>` producing an empty migration; if
/// it does not, regenerate the snapshot with `dotnet ef migrations remove`
/// + `dotnet ef migrations add InitialIdentity`.
/// </summary>
[DbContext(typeof(NexusDbContext))]
public partial class NexusDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
#pragma warning disable 612, 618
        modelBuilder
            .HasAnnotation("ProductVersion", "10.0.0")
            .HasAnnotation("Relational:MaxIdentifierLength", 128);

        SqlServerModelBuilderExtensions.UseIdentityColumns(modelBuilder);

        modelBuilder.Entity("Nexus.Domain.Authorization.Permission", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("Code").IsRequired().HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<string>("Description").HasMaxLength(500).HasColumnType("nvarchar(500)");
            b.Property<string>("Module").IsRequired().HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<string>("Name").IsRequired().HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.HasKey("Id");
            b.HasIndex("Code").IsUnique();
            b.HasIndex("Module", "Code");
            b.ToTable("Permissions");
        });

        modelBuilder.Entity("Nexus.Domain.Authorization.Role", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<string>("Description").HasMaxLength(500).HasColumnType("nvarchar(500)");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<bool>("IsSystem").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<string>("Name").IsRequired().HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "IsSystem");
            b.HasIndex("OrganizationId", "Name").IsUnique().HasFilter("[IsDeleted] = 0");
            b.ToTable("Roles");
        });

        modelBuilder.Entity("Nexus.Domain.Authorization.RolePermission", b =>
        {
            b.Property<Guid>("RoleId").HasColumnType("uniqueidentifier");
            b.Property<Guid>("PermissionId").HasColumnType("uniqueidentifier");
            b.Property<DateTime>("GrantedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("GrantedBy").HasColumnType("uniqueidentifier");
            b.HasKey("RoleId", "PermissionId");
            b.HasIndex("PermissionId", "RoleId");
            b.ToTable("RolePermissions");
        });

        modelBuilder.Entity("Nexus.Domain.Authorization.UserRole", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<Guid?>("AssignedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime>("AssignedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<Guid>("RoleId").HasColumnType("uniqueidentifier");
            b.Property<Guid>("UserId").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "UserId");
            b.HasIndex("OrganizationId", "UserId", "RoleId").IsUnique().HasFilter("[IsDeleted] = 0");
            b.ToTable("UserRoles");
        });

        modelBuilder.Entity("Nexus.Domain.Identity.PasswordResetToken", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<DateTime>("ExpiresAt").HasColumnType("datetime2");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<string>("TokenHash").IsRequired().HasColumnType("char(64)");
            b.Property<DateTime?>("UsedAt").HasColumnType("datetime2");
            b.Property<Guid>("UserId").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("TokenHash").IsUnique();
            b.HasIndex("UserId", "ExpiresAt");
            b.ToTable("PasswordResetTokens");
        });

        modelBuilder.Entity("Nexus.Domain.Identity.RefreshToken", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<string>("CreatedByIp").HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<DateTime>("ExpiresAt").HasColumnType("datetime2");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<string>("ReplacedByTokenHash").HasColumnType("char(64)");
            b.Property<DateTime?>("RevokedAt").HasColumnType("datetime2");
            b.Property<string>("RevokedReason").HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<string>("TokenHash").IsRequired().HasColumnType("char(64)");
            b.Property<Guid>("UserId").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("ExpiresAt");
            b.HasIndex("TokenHash").IsUnique();
            b.HasIndex("UserId", "ExpiresAt");
            b.ToTable("RefreshTokens");
        });

        modelBuilder.Entity("Nexus.Domain.Identity.User", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<string>("Email").IsRequired().HasMaxLength(320).HasColumnType("nvarchar(320)");
            b.Property<bool>("EmailConfirmed").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<string>("FullName").IsRequired().HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<bool>("IsActive").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(true);
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<DateTime?>("LastLoginAt").HasColumnType("datetime2");
            b.Property<string>("PasswordHash").IsRequired().HasColumnType("nvarchar(max)");
            b.Property<string>("PreferredLanguage").HasColumnType("char(2)");
            b.Property<string>("Timezone").HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.HasKey("Id");
            b.HasIndex("Email").IsUnique();
            b.HasIndex("IsActive", "CreatedAt");
            b.ToTable("Users");
        });

        modelBuilder.Entity("Nexus.Domain.Monitoring.AuditLog", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<string>("DetailsJson").HasColumnType("nvarchar(max)");
            b.Property<Guid?>("EntityId").HasColumnType("uniqueidentifier");
            b.Property<string>("EntityType").HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<string>("EventType").IsRequired().HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<string>("IpAddress").HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<Guid?>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<Guid?>("UserId").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "CreatedAt");
            b.HasIndex("OrganizationId", "EntityType", "EntityId", "CreatedAt");
            b.HasIndex("OrganizationId", "EventType", "CreatedAt");
            b.HasIndex("UserId", "CreatedAt");
            b.ToTable("AuditLogs");
        });

        modelBuilder.Entity("Nexus.Domain.Organizations.Organization", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<string>("DefaultLanguage").IsRequired().ValueGeneratedOnAdd().HasColumnType("char(2)").HasDefaultValue("ar");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<string>("Name").IsRequired().HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<Guid>("OwnerUserId").HasColumnType("uniqueidentifier");
            b.Property<string>("Slug").IsRequired().HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Active");
            b.Property<string>("Timezone").IsRequired().ValueGeneratedOnAdd().HasMaxLength(100).HasColumnType("nvarchar(100)").HasDefaultValue("Africa/Cairo");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("Slug").IsUnique();
            b.HasIndex("Status", "CreatedAt");
            b.ToTable("Organizations");
        });

        modelBuilder.Entity("Nexus.Domain.Organizations.OrganizationMembership", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<Guid?>("InvitedBy").HasColumnType("uniqueidentifier");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<DateTime?>("JoinedAt").HasColumnType("datetime2");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Active");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.Property<Guid>("UserId").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "Status");
            b.HasIndex("UserId", "OrganizationId");
            b.HasIndex("OrganizationId", "UserId").IsUnique().HasFilter("[IsDeleted] = 0");
            b.ToTable("OrganizationMemberships");
        });

        modelBuilder.Entity("Nexus.Domain.Agents.Agent", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("AgentType").IsRequired().HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<Guid?>("CurrentConfigId").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<string>("Description").HasMaxLength(1000).HasColumnType("nvarchar(1000)");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<string>("Name").IsRequired().HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Active");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "AgentType").IsUnique().HasFilter("[IsDeleted] = 0");
            b.HasIndex("OrganizationId", "Status");
            b.ToTable("Agents");
        });

        modelBuilder.Entity("Nexus.Domain.Agents.AgentConfig", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<Guid>("AgentId").HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<string>("CredentialReference").HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<string>("EmbeddingModel").IsRequired().ValueGeneratedOnAdd().HasMaxLength(100).HasColumnType("nvarchar(100)").HasDefaultValue("nomic-embed-text:latest");
            b.Property<bool>("IsActive").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<string>("LlmModel").IsRequired().ValueGeneratedOnAdd().HasMaxLength(100).HasColumnType("nvarchar(100)").HasDefaultValue("qwen2.5-coder:7b");
            b.Property<string>("LlmProvider").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Ollama");
            b.Property<int>("MaxRetries").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(2);
            b.Property<int>("MaxTokensPerCall").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(4096);
            b.Property<string>("MemoryConfigJson").HasColumnType("nvarchar(max)");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("StructuredOutputSchemaJson").HasColumnType("nvarchar(max)");
            b.Property<string>("SystemInstructions").IsRequired().HasColumnType("nvarchar(max)");
            b.Property<decimal>("Temperature").ValueGeneratedOnAdd().HasColumnType("decimal(10,4)").HasDefaultValue(0.2m);
            b.Property<int>("TimeoutSeconds").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(300);
            b.Property<int>("TokenBudgetPerExecution").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(50000);
            b.Property<int>("Version").HasColumnType("int");
            b.HasKey("Id");
            b.HasIndex("AgentId").IsUnique().HasFilter("[IsActive] = 1");
            b.HasIndex("AgentId", "Version").IsUnique();
            b.HasIndex("OrganizationId", "AgentId", "CreatedAt");
            b.HasCheckConstraint("CK_AgentConfigs_MaxRetries", "[MaxRetries] BETWEEN 0 AND 5");
            b.HasCheckConstraint("CK_AgentConfigs_MaxTokensPerCall", "[MaxTokensPerCall] > 0");
            b.HasCheckConstraint("CK_AgentConfigs_Temperature", "[Temperature] BETWEEN 0 AND 2");
            b.HasCheckConstraint("CK_AgentConfigs_Timeout", "[TimeoutSeconds] > 0");
            b.HasCheckConstraint("CK_AgentConfigs_TokenBudget", "[TokenBudgetPerExecution] > 0");
            b.HasCheckConstraint("CK_AgentConfigs_Version", "[Version] > 0");
            b.ToTable("AgentConfigs");
        });

        modelBuilder.Entity("Nexus.Domain.Agents.OrganizationToolSetting", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("ConfigJson").HasColumnType("nvarchar(max)");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<bool>("IsEnabled").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(true);
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("ToolCode").IsRequired().HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "ToolCode").IsUnique().HasFilter("[IsDeleted] = 0");
            b.ToTable("OrganizationToolSettings");
        });

        modelBuilder.Entity("Nexus.Domain.Agents.Tool", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("Category").IsRequired().HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<string>("Code").IsRequired().HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<string>("Description").HasMaxLength(1000).HasColumnType("nvarchar(1000)");
            b.Property<bool>("IsReadOnly").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(true);
            b.Property<string>("Name").IsRequired().HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<bool>("RequiresApproval").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.HasKey("Id");
            b.HasIndex("Code").IsUnique();
            b.HasIndex("Category", "Code");
            b.ToTable("Tools");
        });

        modelBuilder.Entity("Nexus.Domain.Agents.ToolPermission", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<Guid>("AgentId").HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<bool>("IsAllowed").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(true);
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<int?>("MaxCallsPerExecution").HasColumnType("int");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<bool?>("RequiresApprovalOverride").HasColumnType("bit");
            b.Property<Guid>("ToolId").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "AgentId", "ToolId").IsUnique().HasFilter("[IsDeleted] = 0");
            b.HasIndex("OrganizationId", "AgentId");
            b.ToTable("ToolPermissions");
        });

        modelBuilder.Entity("Nexus.Domain.Approvals.Approval", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("AgentType").HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<string>("ApprovalKind").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("standard");
            b.Property<int>("ApprovalsReceived").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(0);
            b.Property<string>("AssignedApproverRole").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Admin");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DecidedAt").HasColumnType("datetime2");
            b.Property<Guid?>("DecidedBy").HasColumnType("uniqueidentifier");
            b.Property<string>("Decision").HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<string>("DecisionComment").HasColumnType("nvarchar(max)");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<Guid>("ExecutionId").HasColumnType("uniqueidentifier");
            b.Property<DateTime>("ExpiresAt").HasColumnType("datetime2");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("ProposedActionJson").HasColumnType("nvarchar(max)");
            b.Property<Guid?>("RequestedAgentId").HasColumnType("uniqueidentifier");
            b.Property<Guid?>("RequestedByUserId").HasColumnType("uniqueidentifier");
            b.Property<string>("RequestedModification").HasColumnType("nvarchar(max)");
            b.Property<int>("RequiredApprovals").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(1);
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Pending");
            b.Property<string>("StepId").HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<string>("StepName").HasMaxLength(300).HasColumnType("nvarchar(300)");
            b.Property<string>("Summary").IsRequired().HasColumnType("nvarchar(max)");
            b.Property<Guid?>("TaskId").HasColumnType("uniqueidentifier");
            b.Property<string>("Title").IsRequired().HasMaxLength(300).HasColumnType("nvarchar(300)");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "Status", "ExpiresAt");
            b.HasIndex("OrganizationId", "ExecutionId");
            b.HasIndex("ExpiresAt").HasFilter("[Status] = 'Pending'");
            b.HasIndex("OrganizationId", "DecidedBy", "DecidedAt");
            b.HasCheckConstraint("CK_Approvals_RequiredApprovals", "[RequiredApprovals] BETWEEN 1 AND 2");
            b.HasCheckConstraint("CK_Approvals_ApprovalsReceived", "[ApprovalsReceived] >= 0 AND [ApprovalsReceived] <= [RequiredApprovals]");
            b.HasCheckConstraint("CK_Approvals_ApprovalKind", "[ApprovalKind] IN ('standard','financial','delete')");
            b.ToTable("Approvals");
        });

        modelBuilder.Entity("Nexus.Domain.Approvals.ApprovalHistory", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("Action").IsRequired().HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<Guid>("ApprovalId").HasColumnType("uniqueidentifier");
            b.Property<string>("Comment").HasColumnType("nvarchar(max)");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("ActorId").HasColumnType("uniqueidentifier");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("ApprovalId", "CreatedAt");
            b.HasIndex("OrganizationId", "CreatedAt");
            b.ToTable("ApprovalHistory");
        });

        modelBuilder.Entity("Nexus.Domain.Executions.Execution", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("ClientRequestId").HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<DateTime?>("CompletedAt").HasColumnType("datetime2");
            b.Property<decimal>("CostEstimate").ValueGeneratedOnAdd().HasColumnType("decimal(18,4)").HasDefaultValue(0m);
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<string>("Currency").IsRequired().ValueGeneratedOnAdd().HasColumnType("char(3)").HasDefaultValue("USD");
            b.Property<Guid?>("CurrentAgentId").HasColumnType("uniqueidentifier");
            b.Property<string>("CurrentAgentType").HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<string>("CurrentStep").HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<string>("ErrorCode").HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<string>("ErrorMessage").HasColumnType("nvarchar(max)");
            b.Property<string>("InputJson").HasColumnType("nvarchar(max)");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("OutputJson").HasColumnType("nvarchar(max)");
            b.Property<DateTime?>("StartedAt").HasColumnType("datetime2");
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Pending");
            b.Property<Guid?>("TaskId").HasColumnType("uniqueidentifier");
            b.Property<int>("TotalCompletionTokens").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(0);
            b.Property<int>("TotalPromptTokens").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(0);
            b.Property<int>("TotalTokens").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(0);
            b.Property<Guid>("TriggeredBy").HasColumnType("uniqueidentifier");
            b.Property<string>("TriggerType").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Manual");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.Property<Guid?>("WorkflowDefinitionId").HasColumnType("uniqueidentifier");
            b.Property<int?>("WorkflowDefinitionVersion").HasColumnType("int");
            b.Property<Guid?>("WorkflowId").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "Status", "CreatedAt");
            b.HasIndex("OrganizationId", "WorkflowId", "CreatedAt");
            b.HasIndex("OrganizationId", "TaskId", "CreatedAt");
            b.HasIndex("OrganizationId", "TriggeredBy", "CreatedAt");
            b.HasIndex("OrganizationId", "ClientRequestId").IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
            b.HasIndex("OrganizationId", "CurrentAgentId", "Status");
            b.ToTable("Executions");
        });

        modelBuilder.Entity("Nexus.Domain.Executions.ExecutionStep", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<Guid?>("AgentConfigId").HasColumnType("uniqueidentifier");
            b.Property<Guid?>("AgentId").HasColumnType("uniqueidentifier");
            b.Property<string>("AgentType").HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<DateTime?>("CompletedAt").HasColumnType("datetime2");
            b.Property<int>("CompletionTokens").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(0);
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<long?>("DurationMs").HasColumnType("bigint");
            b.Property<string>("ErrorCode").HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<string>("ErrorMessage").HasColumnType("nvarchar(max)");
            b.Property<Guid>("ExecutionId").HasColumnType("uniqueidentifier");
            b.Property<string>("InputJson").HasColumnType("nvarchar(max)");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("OutputJson").HasColumnType("nvarchar(max)");
            b.Property<int>("PromptTokens").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(0);
            b.Property<int>("RetryCount").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(0);
            b.Property<DateTime?>("StartedAt").HasColumnType("datetime2");
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Pending");
            b.Property<string>("StepKey").HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<int>("StepOrder").HasColumnType("int");
            b.Property<string>("StepType").IsRequired().HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<string>("ToolCode").HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.HasKey("Id");
            b.HasIndex("ExecutionId", "StepOrder").IsUnique();
            b.HasIndex("ExecutionId", "StepKey").IsUnique().HasFilter("[StepKey] IS NOT NULL");
            b.HasIndex("ExecutionId", "CreatedAt");
            b.HasIndex("OrganizationId", "AgentId", "CreatedAt");
            b.HasIndex("OrganizationId", "Status", "CreatedAt");
            b.ToTable("ExecutionSteps");
        });

        modelBuilder.Entity("Nexus.Domain.Messaging.OutboxMessage", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<int>("Attempts").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(0);
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<string>("Exchange").IsRequired().HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<string>("LastError").HasColumnType("nvarchar(max)");
            b.Property<Guid?>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("PayloadJson").IsRequired().HasColumnType("nvarchar(max)");
            b.Property<string>("RoutingKey").IsRequired().HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<DateTime?>("SentAt").HasColumnType("datetime2");
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Pending");
            b.HasKey("Id");
            b.HasIndex("Status", "CreatedAt");
            b.ToTable("OutboxMessages");
        });

        modelBuilder.Entity("Nexus.Domain.Knowledge.KnowledgeDocument", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<int>("ChunkCount").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(0);
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<string>("ErrorCode").HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<string>("ErrorMessage").HasColumnType("nvarchar(max)");
            b.Property<string>("FileType").IsRequired().HasMaxLength(20).HasColumnType("nvarchar(20)");
            b.Property<long>("FileSizeBytes").HasColumnType("bigint");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<string>("Language").IsRequired().ValueGeneratedOnAdd().HasMaxLength(2).HasColumnType("nvarchar(2)").HasDefaultValue("ar");
            b.Property<string>("LogicalDocumentKey").IsRequired().HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("OriginalFileName").IsRequired().HasMaxLength(500).HasColumnType("nvarchar(500)");
            b.Property<Guid?>("PreviousVersionId").HasColumnType("uniqueidentifier");
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Uploaded");
            b.Property<string>("StoragePath").IsRequired().HasMaxLength(1000).HasColumnType("nvarchar(1000)");
            b.Property<string>("Title").IsRequired().HasMaxLength(300).HasColumnType("nvarchar(300)");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.Property<Guid>("UploadedBy").HasColumnType("uniqueidentifier");
            b.Property<int>("Version").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(1);
            b.HasKey("Id");
            b.HasIndex("PreviousVersionId");
            b.HasIndex("OrganizationId", "LogicalDocumentKey", "Version").IsUnique();
            b.HasIndex("OrganizationId", "Status", "CreatedAt");
            b.HasIndex("OrganizationId", "UploadedBy", "CreatedAt");
            b.HasCheckConstraint("CK_KnowledgeDocuments_ChunkCount", "[ChunkCount] >= 0");
            b.HasCheckConstraint("CK_KnowledgeDocuments_FileSize", "[FileSizeBytes] BETWEEN 1 AND 52428800");
            b.HasCheckConstraint("CK_KnowledgeDocuments_FileType", "[FileType] IN ('PDF','DOCX','TXT','MD','CSV')");
            b.HasCheckConstraint("CK_KnowledgeDocuments_Language", "[Language] IN ('ar','en')");
            b.HasCheckConstraint("CK_KnowledgeDocuments_Status", "[Status] IN ('Uploaded','Processing','Ready','Failed')");
            b.HasCheckConstraint("CK_KnowledgeDocuments_Version", "[Version] > 0");
            b.ToTable("KnowledgeDocuments");
        });

        modelBuilder.Entity("Nexus.Domain.Knowledge.KnowledgeChunk", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("ChunkText").IsRequired().HasColumnType("nvarchar(max)");
            b.Property<int>("ChunkIndex").HasColumnType("int");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid>("DocumentId").HasColumnType("uniqueidentifier");
            b.Property<int>("DocumentVersion").HasColumnType("int");
            b.Property<string>("EmbeddingModel").IsRequired().ValueGeneratedOnAdd().HasMaxLength(100).HasColumnType("nvarchar(100)").HasDefaultValue("nomic-embed-text:latest");
            b.Property<string>("EmbeddingStatus").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Pending");
            b.Property<string>("Language").IsRequired().ValueGeneratedOnAdd().HasMaxLength(2).HasColumnType("nvarchar(2)").HasDefaultValue("ar");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<int>("OverlapTokens").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(200);
            b.Property<int>("TokenCount").HasColumnType("int");
            b.HasKey("Id");
            b.HasIndex("DocumentId", "ChunkIndex").IsUnique();
            b.HasIndex("OrganizationId", "DocumentId");
            b.HasIndex("OrganizationId", "EmbeddingStatus");
            b.HasCheckConstraint("CK_KnowledgeChunks_EmbeddingStatus", "[EmbeddingStatus] IN ('Pending','Embedded','Failed')");
            b.HasCheckConstraint("CK_KnowledgeChunks_Language", "[Language] IN ('ar','en')");
            b.HasCheckConstraint("CK_KnowledgeChunks_Overlap", "[OverlapTokens] >= 0");
            b.HasCheckConstraint("CK_KnowledgeChunks_TokenCount", "[TokenCount] > 0");
            b.ToTable("KnowledgeChunks");
        });

        modelBuilder.Entity("Nexus.Domain.Memory.Memory", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("ContentText").IsRequired().HasColumnType("nvarchar(max)");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<string>("EmbeddingModel").IsRequired().ValueGeneratedOnAdd().HasMaxLength(100).HasColumnType("nvarchar(100)").HasDefaultValue("nomic-embed-text:latest");
            b.Property<string>("EmbeddingStatus").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Pending");
            b.Property<DateTime?>("ExpiresAt").HasColumnType("datetime2");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<DateTime?>("LastAccessedAt").HasColumnType("datetime2");
            b.Property<string>("MemoryType").IsRequired().HasMaxLength(50).HasColumnType("nvarchar(50)");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<decimal?>("RelevanceScore").HasColumnType("decimal(10,4)");
            b.Property<string>("Scope").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Organization");
            b.Property<Guid?>("SourceDocumentId").HasColumnType("uniqueidentifier");
            b.Property<Guid?>("SourceExecutionId").HasColumnType("uniqueidentifier");
            b.Property<string>("Title").HasMaxLength(300).HasColumnType("nvarchar(300)");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.Property<Guid?>("UserId").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("ExpiresAt").HasFilter("[ExpiresAt] IS NOT NULL");
            b.HasIndex("OrganizationId", "MemoryType", "CreatedAt");
            b.HasIndex("OrganizationId", "Scope", "MemoryType");
            b.HasIndex("OrganizationId", "UserId", "CreatedAt");
            b.HasCheckConstraint("CK_Memories_EmbeddingStatus", "[EmbeddingStatus] IN ('Pending','Embedded','Failed')");
            b.HasCheckConstraint("CK_Memories_MemoryType", "[MemoryType] IN ('Conversation','Working','LongTerm','Episodic','Semantic','OrgKnowledge')");
            b.HasCheckConstraint("CK_Memories_Relevance", "[RelevanceScore] IS NULL OR ([RelevanceScore] >= 0 AND [RelevanceScore] <= 1)");
            b.HasCheckConstraint("CK_Memories_Scope", "[Scope] IN ('User','Organization')");
            b.HasCheckConstraint("CK_Memories_ScopeUser", "([Scope] = 'User' AND [UserId] IS NOT NULL) OR ([Scope] = 'Organization')");
            b.ToTable("Memories");
        });

        modelBuilder.Entity("Nexus.Domain.Memory.Conversation", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<string>("Language").IsRequired().ValueGeneratedOnAdd().HasMaxLength(2).HasColumnType("nvarchar(2)").HasDefaultValue("ar");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("Title").HasMaxLength(300).HasColumnType("nvarchar(300)");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.Property<Guid>("UserId").HasColumnType("uniqueidentifier");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "UpdatedAt");
            b.HasIndex("OrganizationId", "UserId", "UpdatedAt");
            b.HasCheckConstraint("CK_Conversations_Language", "[Language] IN ('ar','en')");
            b.ToTable("Conversations");
        });

        modelBuilder.Entity("Nexus.Domain.Memory.ConversationMessage", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<string>("CitationsJson").HasColumnType("nvarchar(max)");
            b.Property<string>("Content").IsRequired().HasColumnType("nvarchar(max)");
            b.Property<Guid>("ConversationId").HasColumnType("uniqueidentifier");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("ExecutionId").HasColumnType("uniqueidentifier");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("Role").IsRequired().HasMaxLength(20).HasColumnType("nvarchar(20)");
            b.HasKey("Id");
            b.HasIndex("ConversationId", "CreatedAt");
            b.HasCheckConstraint("CK_ConversationMessages_Role", "[Role] IN ('user','assistant','system')");
            b.ToTable("ConversationMessages");
        });

        modelBuilder.Entity("Nexus.Domain.Workflows.WorkflowDefinition", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<string>("Name").IsRequired().HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<string>("Description").HasMaxLength(1000).HasColumnType("nvarchar(1000)");
            b.Property<int>("Version").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(1);
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Draft");
            b.Property<string>("DefinitionJson").IsRequired().HasColumnType("nvarchar(max)");
            b.Property<int>("MaxDurationSeconds").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(3600);
            b.Property<int>("MaxIterations").ValueGeneratedOnAdd().HasColumnType("int").HasDefaultValue(50);
            b.Property<string>("OnApprovalExpired").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Cancel");
            b.Property<bool>("RequiresApproval").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "Name", "Version").IsUnique();
            b.HasIndex("OrganizationId", "Status", "CreatedAt");
            b.HasCheckConstraint("CK_WorkflowDefinitions_Version", "[Version] > 0");
            b.HasCheckConstraint("CK_WorkflowDefinitions_MaxDuration", "[MaxDurationSeconds] > 0");
            b.HasCheckConstraint("CK_WorkflowDefinitions_MaxIterations", "[MaxIterations] > 0");
            b.HasCheckConstraint("CK_WorkflowDefinitions_Status", "[Status] IN ('Draft','Active','Archived')");
            b.HasCheckConstraint("CK_WorkflowDefinitions_OnApprovalExpired", "[OnApprovalExpired] IN ('Cancel','Pause')");
            b.ToTable("WorkflowDefinitions");
        });

        modelBuilder.Entity("Nexus.Domain.Workflows.Workflow", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<Guid>("WorkflowDefinitionId").HasColumnType("uniqueidentifier");
            b.Property<string>("Name").IsRequired().HasMaxLength(200).HasColumnType("nvarchar(200)");
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Active");
            b.Property<string>("ScheduleCron").HasMaxLength(100).HasColumnType("nvarchar(100)");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "WorkflowDefinitionId");
            b.HasIndex("OrganizationId", "Status");
            b.HasCheckConstraint("CK_Workflows_Status", "[Status] IN ('Active','Paused','Disabled')");
            b.ToTable("Workflows");
        });

        modelBuilder.Entity("Nexus.Domain.Workflows.Task", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uniqueidentifier");
            b.Property<Guid>("OrganizationId").HasColumnType("uniqueidentifier");
            b.Property<Guid?>("WorkflowId").HasColumnType("uniqueidentifier");
            b.Property<string>("Title").IsRequired().HasMaxLength(300).HasColumnType("nvarchar(300)");
            b.Property<string>("Description").HasColumnType("nvarchar(max)");
            b.Property<string>("Status").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Open");
            b.Property<string>("Priority").IsRequired().ValueGeneratedOnAdd().HasMaxLength(50).HasColumnType("nvarchar(50)").HasDefaultValue("Normal");
            b.Property<Guid?>("AssignedTo").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("DueAt").HasColumnType("datetime2");
            b.Property<DateTime?>("CompletedAt").HasColumnType("datetime2");
            b.Property<DateTime>("CreatedAt").ValueGeneratedOnAdd().HasColumnType("datetime2").HasDefaultValueSql("SYSUTCDATETIME()");
            b.Property<Guid?>("CreatedBy").HasColumnType("uniqueidentifier");
            b.Property<DateTime?>("UpdatedAt").HasColumnType("datetime2");
            b.Property<Guid?>("UpdatedBy").HasColumnType("uniqueidentifier");
            b.Property<bool>("IsDeleted").ValueGeneratedOnAdd().HasColumnType("bit").HasDefaultValue(false);
            b.Property<DateTime?>("DeletedAt").HasColumnType("datetime2");
            b.HasKey("Id");
            b.HasIndex("OrganizationId", "Status", "CreatedAt");
            b.HasIndex("OrganizationId", "CreatedBy", "CreatedAt");
            b.HasIndex("OrganizationId", "AssignedTo", "Status");
            b.HasCheckConstraint("CK_Tasks_Status", "[Status] IN ('Open','InProgress','WaitingApproval','Completed','Cancelled')");
            b.HasCheckConstraint("CK_Tasks_Priority", "[Priority] IN ('Low','Normal','High','Urgent')");
            b.ToTable("Tasks");
        });

        modelBuilder.Entity("Nexus.Domain.Authorization.Role", b =>
        {
            b.HasOne("Nexus.Domain.Organizations.Organization", "Organization")
                .WithMany("Roles")
                .HasForeignKey("OrganizationId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Organization");
        });

        modelBuilder.Entity("Nexus.Domain.Authorization.RolePermission", b =>
        {
            b.HasOne("Nexus.Domain.Authorization.Permission", "Permission")
                .WithMany("RolePermissions")
                .HasForeignKey("PermissionId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.HasOne("Nexus.Domain.Authorization.Role", "Role")
                .WithMany("RolePermissions")
                .HasForeignKey("RoleId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Permission");
            b.Navigation("Role");
        });

        modelBuilder.Entity("Nexus.Domain.Authorization.UserRole", b =>
        {
            b.HasOne("Nexus.Domain.Organizations.Organization", null)
                .WithMany()
                .HasForeignKey("OrganizationId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.HasOne("Nexus.Domain.Authorization.Role", "Role")
                .WithMany("UserRoles")
                .HasForeignKey("RoleId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.HasOne("Nexus.Domain.Identity.User", "User")
                .WithMany()
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Role");
            b.Navigation("User");
        });

        modelBuilder.Entity("Nexus.Domain.Identity.PasswordResetToken", b =>
        {
            b.HasOne("Nexus.Domain.Identity.User", "User")
                .WithMany()
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("User");
        });

        modelBuilder.Entity("Nexus.Domain.Identity.RefreshToken", b =>
        {
            b.HasOne("Nexus.Domain.Identity.User", "User")
                .WithMany("RefreshTokens")
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("User");
        });

        modelBuilder.Entity("Nexus.Domain.Organizations.OrganizationMembership", b =>
        {
            b.HasOne("Nexus.Domain.Organizations.Organization", "Organization")
                .WithMany("Memberships")
                .HasForeignKey("OrganizationId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.HasOne("Nexus.Domain.Identity.User", "User")
                .WithMany("Memberships")
                .HasForeignKey("UserId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Organization");
            b.Navigation("User");
        });

        modelBuilder.Entity("Nexus.Domain.Agents.Agent", b =>
        {
            b.HasOne("Nexus.Domain.Agents.AgentConfig", "CurrentConfig")
                .WithMany()
                .HasForeignKey("CurrentConfigId")
                .OnDelete(DeleteBehavior.NoAction);
            b.Navigation("CurrentConfig");
        });

        modelBuilder.Entity("Nexus.Domain.Agents.AgentConfig", b =>
        {
            b.HasOne("Nexus.Domain.Agents.Agent", "Agent")
                .WithMany("Configs")
                .HasForeignKey("AgentId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Agent");
        });

        modelBuilder.Entity("Nexus.Domain.Agents.ToolPermission", b =>
        {
            b.HasOne("Nexus.Domain.Agents.Agent", "Agent")
                .WithMany("ToolPermissions")
                .HasForeignKey("AgentId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.HasOne("Nexus.Domain.Agents.Tool", "Tool")
                .WithMany()
                .HasForeignKey("ToolId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Agent");
            b.Navigation("Tool");
        });

        modelBuilder.Entity("Nexus.Domain.Approvals.Approval", b =>
        {
            b.HasOne("Nexus.Domain.Executions.Execution", null)
                .WithMany()
                .HasForeignKey("ExecutionId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.HasOne("Nexus.Domain.Agents.Agent", null)
                .WithMany()
                .HasForeignKey("RequestedAgentId")
                .OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity("Nexus.Domain.Approvals.ApprovalHistory", b =>
        {
            b.HasOne("Nexus.Domain.Approvals.Approval", "Approval")
                .WithMany()
                .HasForeignKey("ApprovalId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Approval");
        });

        modelBuilder.Entity("Nexus.Domain.Executions.Execution", b =>
        {
            b.HasOne("Nexus.Domain.Agents.Agent", null)
                .WithMany()
                .HasForeignKey("CurrentAgentId")
                .OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity("Nexus.Domain.Executions.ExecutionStep", b =>
        {
            b.HasOne("Nexus.Domain.Executions.Execution", "Execution")
                .WithMany("Steps")
                .HasForeignKey("ExecutionId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.HasOne("Nexus.Domain.Agents.Agent", null)
                .WithMany()
                .HasForeignKey("AgentId")
                .OnDelete(DeleteBehavior.NoAction);
            b.HasOne("Nexus.Domain.Agents.AgentConfig", null)
                .WithMany()
                .HasForeignKey("AgentConfigId")
                .OnDelete(DeleteBehavior.NoAction);
            b.Navigation("Execution");
        });

        modelBuilder.Entity("Nexus.Domain.Agents.Agent", b =>
        {
            b.Navigation("Configs");
            b.Navigation("ToolPermissions");
        });

        modelBuilder.Entity("Nexus.Domain.Executions.Execution", b =>
        {
            b.Navigation("Steps");
        });

        modelBuilder.Entity("Nexus.Domain.Authorization.Permission", b =>
        {
            b.Navigation("RolePermissions");
        });

        modelBuilder.Entity("Nexus.Domain.Authorization.Role", b =>
        {
            b.Navigation("RolePermissions");
            b.Navigation("UserRoles");
        });

        modelBuilder.Entity("Nexus.Domain.Identity.User", b =>
        {
            b.Navigation("Memberships");
            b.Navigation("RefreshTokens");
        });

        modelBuilder.Entity("Nexus.Domain.Organizations.Organization", b =>
        {
            b.Navigation("Memberships");
            b.Navigation("Roles");
        });
        modelBuilder.Entity("Nexus.Domain.Knowledge.KnowledgeDocument", b =>
        {
            b.HasOne("Nexus.Domain.Knowledge.KnowledgeDocument", "PreviousVersion")
                .WithMany()
                .HasForeignKey("PreviousVersionId")
                .OnDelete(DeleteBehavior.NoAction);
            b.Navigation("PreviousVersion");
        });

        modelBuilder.Entity("Nexus.Domain.Knowledge.KnowledgeChunk", b =>
        {
            b.HasOne("Nexus.Domain.Knowledge.KnowledgeDocument", "Document")
                .WithMany("Chunks")
                .HasForeignKey("DocumentId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Document");
        });

        modelBuilder.Entity("Nexus.Domain.Memory.ConversationMessage", b =>
        {
            b.HasOne("Nexus.Domain.Memory.Conversation", "Conversation")
                .WithMany("Messages")
                .HasForeignKey("ConversationId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Conversation");
        });

        modelBuilder.Entity("Nexus.Domain.Knowledge.KnowledgeDocument", b =>
        {
            b.Navigation("Chunks");
        });

        // Ordering rule (fixed 2026-11-30): a bare b.Navigation("X") throws
        // unless the navigation already exists, and these snapshot entity
        // types are Dictionary-backed, so navigations exist ONLY after the
        // HasOne/WithMany that creates them. Dependent-side blocks first,
        // principal-side Navigation blocks after them — the pattern the
        // rest of this file already follows.
        modelBuilder.Entity("Nexus.Domain.Workflows.Workflow", b =>
        {
            b.HasOne("Nexus.Domain.Workflows.WorkflowDefinition", "Definition")
                .WithMany("Instances")
                .HasForeignKey("WorkflowDefinitionId")
                .OnDelete(DeleteBehavior.NoAction)
                .IsRequired();
            b.Navigation("Definition");
        });

        modelBuilder.Entity("Nexus.Domain.Workflows.Task", b =>
        {
            b.HasOne("Nexus.Domain.Workflows.Workflow", "Workflow")
                .WithMany("Tasks")
                .HasForeignKey("WorkflowId")
                .OnDelete(DeleteBehavior.NoAction);
            b.Navigation("Workflow");
        });

        modelBuilder.Entity("Nexus.Domain.Workflows.WorkflowDefinition", b =>
        {
            b.Navigation("Instances");
        });

        modelBuilder.Entity("Nexus.Domain.Workflows.Workflow", b =>
        {
            b.Navigation("Tasks");
        });

        modelBuilder.Entity("Nexus.Domain.Memory.Conversation", b =>
        {
            b.Navigation("Messages");
        });

#pragma warning restore 612, 618
    }
}
