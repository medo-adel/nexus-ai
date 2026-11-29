using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nexus.Infrastructure.Persistence.Migrations;

/// <summary>
/// Phase 6 migration: Workflow Engine tables (WorkflowDefinitions,
/// Workflows, Tasks) + the two-approver columns on Approvals
/// (RequiredApprovals, ApprovalsReceived, ApprovalKind).
///
/// HAND-WRITTEN (this VM has no .NET SDK, so `dotnet ef migrations add`
/// could not generate it). Verify on Mohamed's device:
///   dotnet ef database update --project src/Nexus.Api
///   dotnet ef migrations add VerifyPhase6NoChanges --project src/Nexus.Api
/// Expected: the verify migration is EMPTY. If it is not empty, the
/// hand-written snapshot drifted — regenerate it, do not hand-edit the
/// model, and record what changed.
///
/// DEVIATION from entities §7.1: the doc specifies an `is_active` bit on
/// workflow_definitions; the contract (§8.1) needs draft|active|archived,
/// so the migration stores a `Status` column instead (see
/// WorkflowDefinition.cs). No `is_active` column exists.
/// </summary>
// Fixed 2026-11-30: without these two attributes EF Core found NO
// migrations at runtime (see 20261129_InitialIdentity.cs).
[DbContext(typeof(NexusDbContext))]
[Migration("20261129_Phase6WorkflowEngine")]
public partial class Phase6WorkflowEngine : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "WorkflowDefinitions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                Version = table.Column<int>(type: "int", nullable: false, defaultValue: 1),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Draft"),
                DefinitionJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                MaxDurationSeconds = table.Column<int>(type: "int", nullable: false, defaultValue: 3600),
                MaxIterations = table.Column<int>(type: "int", nullable: false, defaultValue: 50),
                OnApprovalExpired = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Cancel"),
                RequiresApproval = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WorkflowDefinitions", x => x.Id);
                table.CheckConstraint("CK_WorkflowDefinitions_Version", "[Version] > 0");
                table.CheckConstraint("CK_WorkflowDefinitions_MaxDuration", "[MaxDurationSeconds] > 0");
                table.CheckConstraint("CK_WorkflowDefinitions_MaxIterations", "[MaxIterations] > 0");
                table.CheckConstraint("CK_WorkflowDefinitions_Status", "[Status] IN ('Draft','Active','Archived')");
                table.CheckConstraint("CK_WorkflowDefinitions_OnApprovalExpired", "[OnApprovalExpired] IN ('Cancel','Pause')");
            });

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowDefinitions_OrganizationId_Name_Version",
            table: "WorkflowDefinitions",
            columns: new[] { "OrganizationId", "Name", "Version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowDefinitions_OrganizationId_Status_CreatedAt",
            table: "WorkflowDefinitions",
            columns: new[] { "OrganizationId", "Status", "CreatedAt" });

        migrationBuilder.CreateTable(
            name: "Workflows",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WorkflowDefinitionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Active"),
                ScheduleCron = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Workflows", x => x.Id);
                table.CheckConstraint("CK_Workflows_Status", "[Status] IN ('Active','Paused','Disabled')");
                table.ForeignKey(
                    name: "FK_Workflows_WorkflowDefinitions_WorkflowDefinitionId",
                    column: x => x.WorkflowDefinitionId,
                    principalTable: "WorkflowDefinitions",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateIndex(
            name: "IX_Workflows_OrganizationId_WorkflowDefinitionId",
            table: "Workflows",
            columns: new[] { "OrganizationId", "WorkflowDefinitionId" });

        migrationBuilder.CreateIndex(
            name: "IX_Workflows_OrganizationId_Status",
            table: "Workflows",
            columns: new[] { "OrganizationId", "Status" });

        migrationBuilder.CreateTable(
            name: "Tasks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                WorkflowId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                Description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Open"),
                Priority = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Normal"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                AssignedTo = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                DueAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Tasks", x => x.Id);
                table.CheckConstraint("CK_Tasks_Status", "[Status] IN ('Open','InProgress','WaitingApproval','Completed','Cancelled')");
                table.CheckConstraint("CK_Tasks_Priority", "[Priority] IN ('Low','Normal','High','Urgent')");
                table.ForeignKey(
                    name: "FK_Tasks_Workflows_WorkflowId",
                    column: x => x.WorkflowId,
                    principalTable: "Workflows",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateIndex(
            name: "IX_Tasks_OrganizationId_Status_CreatedAt",
            table: "Tasks",
            columns: new[] { "OrganizationId", "Status", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Tasks_OrganizationId_CreatedBy_CreatedAt",
            table: "Tasks",
            columns: new[] { "OrganizationId", "CreatedBy", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Tasks_OrganizationId_AssignedTo_Status",
            table: "Tasks",
            columns: new[] { "OrganizationId", "AssignedTo", "Status" });

        // Two-approver rule (Phase 6): financial/delete approvals need two
        // distinct approvers; standard approvals need one.
        migrationBuilder.AddColumn<int>(
            name: "RequiredApprovals",
            table: "Approvals",
            type: "int",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<int>(
            name: "ApprovalsReceived",
            table: "Approvals",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "ApprovalKind",
            table: "Approvals",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: false,
            defaultValue: "standard");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Approvals_RequiredApprovals",
            table: "Approvals",
            sql: "[RequiredApprovals] BETWEEN 1 AND 2");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Approvals_ApprovalsReceived",
            table: "Approvals",
            sql: "[ApprovalsReceived] >= 0 AND [ApprovalsReceived] <= [RequiredApprovals]");

        migrationBuilder.AddCheckConstraint(
            name: "CK_Approvals_ApprovalKind",
            table: "Approvals",
            sql: "[ApprovalKind] IN ('standard','financial','delete')");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_Approvals_RequiredApprovals",
            table: "Approvals");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Approvals_ApprovalsReceived",
            table: "Approvals");

        migrationBuilder.DropCheckConstraint(
            name: "CK_Approvals_ApprovalKind",
            table: "Approvals");

        migrationBuilder.DropColumn(
            name: "RequiredApprovals",
            table: "Approvals");

        migrationBuilder.DropColumn(
            name: "ApprovalsReceived",
            table: "Approvals");

        migrationBuilder.DropColumn(
            name: "ApprovalKind",
            table: "Approvals");

        migrationBuilder.DropTable(name: "Tasks");

        migrationBuilder.DropTable(name: "Workflows");

        migrationBuilder.DropTable(name: "WorkflowDefinitions");
    }
}
