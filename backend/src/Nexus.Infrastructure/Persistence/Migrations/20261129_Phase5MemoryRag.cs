using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nexus.Infrastructure.Persistence.Migrations;

/// <summary>
/// Phase 5 migration: Memory / RAG tables (KnowledgeDocuments,
/// KnowledgeChunks, Memories, Conversations, ConversationMessages).
///
/// HAND-WRITTEN (this VM has no .NET SDK, so `dotnet ef migrations add`
/// could not generate it). Verify on Mohamed's device:
///   dotnet ef database update --project src/Nexus.Api
///   dotnet ef migrations add VerifyPhase5NoChanges --project src/Nexus.Api
/// Expected: the verify migration is EMPTY. If it is not empty, the
/// hand-written snapshot drifted — regenerate it, do not hand-edit the
/// model, and record what changed.
/// </summary>
// Fixed 2026-11-30: without these two attributes EF Core found NO
// migrations at runtime (see 20261129_InitialIdentity.cs).
[DbContext(typeof(NexusDbContext))]
[Migration("20261129_Phase5MemoryRag")]
public partial class Phase5MemoryRag : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "KnowledgeDocuments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                OriginalFileName = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                FileType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                FileSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                StoragePath = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                Language = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: false, defaultValue: "ar"),
                Version = table.Column<int>(type: "int", nullable: false, defaultValue: 1),
                PreviousVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                LogicalDocumentKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Status = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Uploaded"),
                ChunkCount = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                ErrorCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                ErrorMessage = table.Column<string>(type: "nvarchar(max)", nullable: true),
                UploadedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnowledgeDocuments", x => x.Id);
                table.CheckConstraint("CK_KnowledgeDocuments_FileType", "[FileType] IN ('PDF','DOCX','TXT','MD','CSV')");
                table.CheckConstraint("CK_KnowledgeDocuments_FileSize", "[FileSizeBytes] BETWEEN 1 AND 52428800");
                table.CheckConstraint("CK_KnowledgeDocuments_Language", "[Language] IN ('ar','en')");
                table.CheckConstraint("CK_KnowledgeDocuments_Status", "[Status] IN ('Uploaded','Processing','Ready','Failed')");
                table.CheckConstraint("CK_KnowledgeDocuments_Version", "[Version] > 0");
                table.CheckConstraint("CK_KnowledgeDocuments_ChunkCount", "[ChunkCount] >= 0");
            });

        migrationBuilder.CreateTable(
            name: "KnowledgeChunks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                DocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ChunkIndex = table.Column<int>(type: "int", nullable: false),
                ChunkText = table.Column<string>(type: "nvarchar(max)", nullable: false),
                TokenCount = table.Column<int>(type: "int", nullable: false),
                OverlapTokens = table.Column<int>(type: "int", nullable: false, defaultValue: 200),
                Language = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: false, defaultValue: "ar"),
                DocumentVersion = table.Column<int>(type: "int", nullable: false),
                EmbeddingModel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, defaultValue: "nomic-embed-text:latest"),
                EmbeddingStatus = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Pending"),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnowledgeChunks", x => x.Id);
                table.CheckConstraint("CK_KnowledgeChunks_TokenCount", "[TokenCount] > 0");
                table.CheckConstraint("CK_KnowledgeChunks_Overlap", "[OverlapTokens] >= 0");
                table.CheckConstraint("CK_KnowledgeChunks_Language", "[Language] IN ('ar','en')");
                table.CheckConstraint("CK_KnowledgeChunks_EmbeddingStatus", "[EmbeddingStatus] IN ('Pending','Embedded','Failed')");
            });

        migrationBuilder.CreateTable(
            name: "Memories",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                MemoryType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Scope = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Organization"),
                Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                ContentText = table.Column<string>(type: "nvarchar(max)", nullable: false),
                RelevanceScore = table.Column<decimal>(type: "decimal(10,4)", nullable: true),
                SourceExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                SourceDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                EmbeddingModel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, defaultValue: "nomic-embed-text:latest"),
                EmbeddingStatus = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, defaultValue: "Pending"),
                LastAccessedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Memories", x => x.Id);
                table.CheckConstraint("CK_Memories_MemoryType", "[MemoryType] IN ('Conversation','Working','LongTerm','Episodic','Semantic','OrgKnowledge')");
                table.CheckConstraint("CK_Memories_Scope", "[Scope] IN ('User','Organization')");
                table.CheckConstraint("CK_Memories_ScopeUser", "([Scope] = 'User' AND [UserId] IS NOT NULL) OR ([Scope] = 'Organization')");
                table.CheckConstraint("CK_Memories_EmbeddingStatus", "[EmbeddingStatus] IN ('Pending','Embedded','Failed')");
                table.CheckConstraint("CK_Memories_Relevance", "[RelevanceScore] IS NULL OR ([RelevanceScore] >= 0 AND [RelevanceScore] <= 1)");
            });

        migrationBuilder.CreateTable(
            name: "Conversations",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                Language = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: false, defaultValue: "ar"),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Conversations", x => x.Id);
                table.CheckConstraint("CK_Conversations_Language", "[Language] IN ('ar','en')");
            });

        migrationBuilder.CreateTable(
            name: "ConversationMessages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Role = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ExecutionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CitationsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ConversationMessages", x => x.Id);
                table.CheckConstraint("CK_ConversationMessages_Role", "[Role] IN ('user','assistant','system')");
            });

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeDocuments_OrganizationId_LogicalDocumentKey_Version",
            table: "KnowledgeDocuments",
            columns: new[] { "OrganizationId", "LogicalDocumentKey", "Version" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeDocuments_OrganizationId_Status_CreatedAt",
            table: "KnowledgeDocuments",
            columns: new[] { "OrganizationId", "Status", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeDocuments_OrganizationId_UploadedBy_CreatedAt",
            table: "KnowledgeDocuments",
            columns: new[] { "OrganizationId", "UploadedBy", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeDocuments_PreviousVersionId",
            table: "KnowledgeDocuments",
            column: "PreviousVersionId");
        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeChunks_DocumentId_ChunkIndex",
            table: "KnowledgeChunks",
            columns: new[] { "DocumentId", "ChunkIndex" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeChunks_OrganizationId_DocumentId",
            table: "KnowledgeChunks",
            columns: new[] { "OrganizationId", "DocumentId" });
        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeChunks_OrganizationId_EmbeddingStatus",
            table: "KnowledgeChunks",
            columns: new[] { "OrganizationId", "EmbeddingStatus" });
        migrationBuilder.CreateIndex(
            name: "IX_Memories_OrganizationId_MemoryType_CreatedAt",
            table: "Memories",
            columns: new[] { "OrganizationId", "MemoryType", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_Memories_OrganizationId_UserId_CreatedAt",
            table: "Memories",
            columns: new[] { "OrganizationId", "UserId", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_Memories_OrganizationId_Scope_MemoryType",
            table: "Memories",
            columns: new[] { "OrganizationId", "Scope", "MemoryType" });
        migrationBuilder.CreateIndex(
            name: "IX_Memories_ExpiresAt",
            table: "Memories",
            column: "ExpiresAt",
            filter: "[ExpiresAt] IS NOT NULL");
        migrationBuilder.CreateIndex(
            name: "IX_Conversations_OrganizationId_UserId_UpdatedAt",
            table: "Conversations",
            columns: new[] { "OrganizationId", "UserId", "UpdatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_Conversations_OrganizationId_UpdatedAt",
            table: "Conversations",
            columns: new[] { "OrganizationId", "UpdatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_ConversationMessages_ConversationId_CreatedAt",
            table: "ConversationMessages",
            columns: new[] { "ConversationId", "CreatedAt" });

        migrationBuilder.AddForeignKey(
            name: "FK_KnowledgeDocuments_KnowledgeDocuments_PreviousVersionId",
            table: "KnowledgeDocuments",
            column: "PreviousVersionId",
            principalTable: "KnowledgeDocuments",
            principalColumn: "Id",
            onDelete: ReferentialAction.NoAction);
        migrationBuilder.AddForeignKey(
            name: "FK_KnowledgeChunks_KnowledgeDocuments_DocumentId",
            table: "KnowledgeChunks",
            column: "DocumentId",
            principalTable: "KnowledgeDocuments",
            principalColumn: "Id",
            onDelete: ReferentialAction.NoAction);
        migrationBuilder.AddForeignKey(
            name: "FK_ConversationMessages_Conversations_ConversationId",
            table: "ConversationMessages",
            column: "ConversationId",
            principalTable: "Conversations",
            principalColumn: "Id",
            onDelete: ReferentialAction.NoAction);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_ConversationMessages_Conversations_ConversationId",
            table: "ConversationMessages");
        migrationBuilder.DropForeignKey(
            name: "FK_KnowledgeChunks_KnowledgeDocuments_DocumentId",
            table: "KnowledgeChunks");
        migrationBuilder.DropForeignKey(
            name: "FK_KnowledgeDocuments_KnowledgeDocuments_PreviousVersionId",
            table: "KnowledgeDocuments");
        migrationBuilder.DropTable(name: "ConversationMessages");
        migrationBuilder.DropTable(name: "Conversations");
        migrationBuilder.DropTable(name: "Memories");
        migrationBuilder.DropTable(name: "KnowledgeChunks");
        migrationBuilder.DropTable(name: "KnowledgeDocuments");
    }
}
