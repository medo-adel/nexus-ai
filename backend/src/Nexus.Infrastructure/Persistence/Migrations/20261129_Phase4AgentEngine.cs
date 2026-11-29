using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nexus.Infrastructure.Persistence.Migrations;

/// <summary>
/// Phase 4 migration: Agent Engine tables (Agents, AgentConfigs, Tools,
/// ToolPermissions, OrganizationToolSettings, Executions, ExecutionSteps,
/// Approvals, ApprovalHistory, OutboxMessages).
///
/// HAND-WRITTEN (this VM has no .NET SDK, so `dotnet ef migrations add`
/// could not generate it). Verify on Mohamed's device:
///   dotnet ef database update --project src/Nexus.Infrastructure --startup-project src/Nexus.Api
/// and confirm a second empty migration reports no model changes
/// (`dotnet ef migrations add VerifyPhase4 --dry-run`). If the snapshot
/// drifted, regenerate with `dotnet ef migrations remove` +
/// `dotnet ef migrations add Phase4AgentEngine`.
/// Tool catalog rows are NOT seeded here: ToolSeed.SeedAsync seeds them
/// at startup (like PermissionSeed in Phase 3).
/// </summary>
// Fixed 2026-11-30: without these two attributes EF Core found NO
// migrations at runtime (see 20261129_InitialIdentity.cs).
[DbContext(typeof(NexusDbContext))]
[Migration("20261129_Phase4AgentEngine")]
public partial class Phase4AgentEngine : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Tools",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Code = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                Category = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                IsReadOnly = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                RequiresApproval = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Tools", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Agents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AgentType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Active"),
                CurrentConfigId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Agents", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "AgentConfigs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AgentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Version = table.Column<int>(type: "int", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                LlmProvider = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Ollama"),
                LlmModel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, defaultValue: "qwen2.5-coder:7b"),
                EmbeddingModel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, defaultValue: "nomic-embed-text:latest"),
                SystemInstructions = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Temperature = table.Column<decimal>(type: "decimal(10,4)", nullable: false, defaultValue: 0.2m),
                MaxTokensPerCall = table.Column<int>(type: "int", nullable: false, defaultValue: 4096),
                TokenBudgetPerExecution = table.Column<int>(type: "int", nullable: false, defaultValue: 50000),
                TimeoutSeconds = table.Column<int>(type: "int", nullable: false, defaultValue: 300),
                MaxRetries = table.Column<int>(type: "int", nullable: false, defaultValue: 2),
                MemoryConfigJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                StructuredOutputSchemaJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CredentialReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgentConfigs", x => x.Id);
                table.ForeignKey(
                    name: "FK_AgentConfigs_Agents_AgentId",
                    column: x => x.AgentId,
                    principalTable: "Agents",
                    principalColumn: "Id");
                table.CheckConstraint("CK_AgentConfigs_Temperature", "[Temperature] BETWEEN 0 AND 2");
                table.CheckConstraint("CK_AgentConfigs_MaxTokensPerCall", "[MaxTokensPerCall] > 0");
                table.CheckConstraint("CK_AgentConfigs_TokenBudget", "[TokenBudgetPerExecution] > 0");
                table.CheckConstraint("CK_AgentConfigs_Timeout", "[TimeoutSeconds] > 0");
                table.CheckConstraint("CK_AgentConfigs_MaxRetries", "[MaxRetries] BETWEEN 0 AND 5");
                table.CheckConstraint("CK_AgentConfigs_Version", "[Version] > 0");
            });

        migrationBuilder.CreateTable(
            name: "ToolPermissions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                AgentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ToolId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                IsAllowed = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                MaxCallsPerExecution = table.Column<int>(type: "int", nullable: true),
                RequiresApprovalOverride = table.Column<bool>(type: "bit", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ToolPermissions", x => x.Id);
                table.ForeignKey(
                    name: "FK_ToolPermissions_Agents_AgentId",
                    column: x => x.AgentId,
                    principalTable: "Agents",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ToolPermissions_Tools_ToolId",
                    column: x => x.ToolId,
                    principalTable: "Tools",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "OrganizationToolSettings",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ToolCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                IsEnabled = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                ConfigJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrganizationToolSettings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Executions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WorkflowId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                WorkflowDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                WorkflowDefinitionVersion = table.Column<int>(type: "int", nullable: true),
                TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                TriggeredBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                TriggerType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Manual"),
                ClientRequestId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Pending"),
                CurrentAgentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CurrentAgentType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                CurrentStep = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                InputJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                OutputJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                TotalPromptTokens = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                TotalCompletionTokens = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                TotalTokens = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                CostEstimate = table.Column<decimal>(type: "decimal(18,4)", nullable: false, defaultValue: 0m),
                Currency = table.Column<string>(type: "char(3)", nullable: false, defaultValue: "USD"),
                ErrorCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                ErrorMessage = table.Column<string>(type: "nvarchar(max)", nullable: true),
                StartedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Executions", x => x.Id);
                table.ForeignKey(
                    name: "FK_Executions_Agents_CurrentAgentId",
                    column: x => x.CurrentAgentId,
                    principalTable: "Agents",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "ExecutionSteps",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                StepOrder = table.Column<int>(type: "int", nullable: false),
                StepKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                AgentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                AgentConfigId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                AgentType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                StepType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                ToolCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Pending"),
                InputJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                OutputJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                PromptTokens = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                CompletionTokens = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                DurationMs = table.Column<long>(type: "bigint", nullable: true),
                RetryCount = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                ErrorCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                ErrorMessage = table.Column<string>(type: "nvarchar(max)", nullable: true),
                StartedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ExecutionSteps", x => x.Id);
                table.ForeignKey(
                    name: "FK_ExecutionSteps_Executions_ExecutionId",
                    column: x => x.ExecutionId,
                    principalTable: "Executions",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ExecutionSteps_Agents_AgentId",
                    column: x => x.AgentId,
                    principalTable: "Agents",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ExecutionSteps_AgentConfigs_AgentConfigId",
                    column: x => x.AgentConfigId,
                    principalTable: "AgentConfigs",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "Approvals",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                TaskId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                RequestedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                RequestedAgentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                StepId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                StepName = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                AgentType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                Summary = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ProposedActionJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Pending"),
                AssignedApproverRole = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Admin"),
                DecidedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Decision = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                DecisionComment = table.Column<string>(type: "nvarchar(max)", nullable: true),
                RequestedModification = table.Column<string>(type: "nvarchar(max)", nullable: true),
                ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                DecidedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Approvals", x => x.Id);
                table.ForeignKey(
                    name: "FK_Approvals_Executions_ExecutionId",
                    column: x => x.ExecutionId,
                    principalTable: "Executions",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_Approvals_Agents_RequestedAgentId",
                    column: x => x.RequestedAgentId,
                    principalTable: "Agents",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "ApprovalHistory",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ApprovalId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Action = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Comment = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApprovalHistory", x => x.Id);
                table.ForeignKey(
                    name: "FK_ApprovalHistory_Approvals_ApprovalId",
                    column: x => x.ApprovalId,
                    principalTable: "Approvals",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "OutboxMessages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                RoutingKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Exchange = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Pending"),
                Attempts = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                LastError = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                SentAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OutboxMessages", x => x.Id);
            });

        // Agents.CurrentConfigId -> AgentConfigs (added after both tables exist).
        migrationBuilder.AddForeignKey(
            name: "FK_Agents_AgentConfigs_CurrentConfigId",
            table: "Agents",
            column: "CurrentConfigId",
            principalTable: "AgentConfigs",
            principalColumn: "Id");

        migrationBuilder.CreateIndex(
            name: "IX_Agents_OrganizationId_AgentType",
            table: "Agents",
            columns: new[] { "OrganizationId", "AgentType" },
            unique: true,
            filter: "[IsDeleted] = 0");
        migrationBuilder.CreateIndex(
            name: "IX_Agents_OrganizationId_Status",
            table: "Agents",
            columns: new[] { "OrganizationId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_AgentConfigs_AgentId_Version",
            table: "AgentConfigs",
            columns: new[] { "AgentId", "Version" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_AgentConfigs_AgentId",
            table: "AgentConfigs",
            column: "AgentId",
            unique: true,
            filter: "[IsActive] = 1");
        migrationBuilder.CreateIndex(
            name: "IX_AgentConfigs_OrganizationId_AgentId_CreatedAt",
            table: "AgentConfigs",
            columns: new[] { "OrganizationId", "AgentId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Tools_Code",
            table: "Tools",
            column: "Code",
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_Tools_Category_Code",
            table: "Tools",
            columns: new[] { "Category", "Code" });

        migrationBuilder.CreateIndex(
            name: "IX_ToolPermissions_OrganizationId_AgentId_ToolId",
            table: "ToolPermissions",
            columns: new[] { "OrganizationId", "AgentId", "ToolId" },
            unique: true,
            filter: "[IsDeleted] = 0");
        migrationBuilder.CreateIndex(
            name: "IX_ToolPermissions_OrganizationId_AgentId",
            table: "ToolPermissions",
            columns: new[] { "OrganizationId", "AgentId" });

        migrationBuilder.CreateIndex(
            name: "IX_OrganizationToolSettings_OrganizationId_ToolCode",
            table: "OrganizationToolSettings",
            columns: new[] { "OrganizationId", "ToolCode" },
            unique: true,
            filter: "[IsDeleted] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Executions_OrganizationId_Status_CreatedAt",
            table: "Executions",
            columns: new[] { "OrganizationId", "Status", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_Executions_OrganizationId_WorkflowId_CreatedAt",
            table: "Executions",
            columns: new[] { "OrganizationId", "WorkflowId", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_Executions_OrganizationId_TaskId_CreatedAt",
            table: "Executions",
            columns: new[] { "OrganizationId", "TaskId", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_Executions_OrganizationId_TriggeredBy_CreatedAt",
            table: "Executions",
            columns: new[] { "OrganizationId", "TriggeredBy", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_Executions_OrganizationId_ClientRequestId",
            table: "Executions",
            columns: new[] { "OrganizationId", "ClientRequestId" },
            unique: true,
            filter: "[ClientRequestId] IS NOT NULL");
        migrationBuilder.CreateIndex(
            name: "IX_Executions_OrganizationId_CurrentAgentId_Status",
            table: "Executions",
            columns: new[] { "OrganizationId", "CurrentAgentId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_ExecutionSteps_ExecutionId_StepOrder",
            table: "ExecutionSteps",
            columns: new[] { "ExecutionId", "StepOrder" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_ExecutionSteps_ExecutionId_StepKey",
            table: "ExecutionSteps",
            columns: new[] { "ExecutionId", "StepKey" },
            unique: true,
            filter: "[StepKey] IS NOT NULL");
        migrationBuilder.CreateIndex(
            name: "IX_ExecutionSteps_ExecutionId_CreatedAt",
            table: "ExecutionSteps",
            columns: new[] { "ExecutionId", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_ExecutionSteps_OrganizationId_AgentId_CreatedAt",
            table: "ExecutionSteps",
            columns: new[] { "OrganizationId", "AgentId", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_ExecutionSteps_OrganizationId_Status_CreatedAt",
            table: "ExecutionSteps",
            columns: new[] { "OrganizationId", "Status", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Approvals_OrganizationId_Status_ExpiresAt",
            table: "Approvals",
            columns: new[] { "OrganizationId", "Status", "ExpiresAt" });
        migrationBuilder.CreateIndex(
            name: "IX_Approvals_OrganizationId_ExecutionId",
            table: "Approvals",
            columns: new[] { "OrganizationId", "ExecutionId" });
        migrationBuilder.CreateIndex(
            name: "IX_Approvals_ExpiresAt",
            table: "Approvals",
            column: "ExpiresAt",
            filter: "[Status] = 'Pending'");
        migrationBuilder.CreateIndex(
            name: "IX_Approvals_OrganizationId_DecidedBy_DecidedAt",
            table: "Approvals",
            columns: new[] { "OrganizationId", "DecidedBy", "DecidedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_ApprovalHistory_ApprovalId_CreatedAt",
            table: "ApprovalHistory",
            columns: new[] { "ApprovalId", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_ApprovalHistory_OrganizationId_CreatedAt",
            table: "ApprovalHistory",
            columns: new[] { "OrganizationId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_OutboxMessages_Status_CreatedAt",
            table: "OutboxMessages",
            columns: new[] { "Status", "CreatedAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "OutboxMessages");
        migrationBuilder.DropTable(name: "ApprovalHistory");
        migrationBuilder.DropTable(name: "Approvals");
        migrationBuilder.DropTable(name: "ExecutionSteps");
        migrationBuilder.DropTable(name: "Executions");
        migrationBuilder.DropTable(name: "OrganizationToolSettings");
        migrationBuilder.DropTable(name: "ToolPermissions");
        migrationBuilder.DropTable(name: "AgentConfigs");
        migrationBuilder.DropTable(name: "Agents");
        migrationBuilder.DropTable(name: "Tools");
    }
}
