using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Memory;

namespace Nexus.Infrastructure.Persistence.Configurations;

/// <summary>KnowledgeDocument (docs/database/02-entities.md §9.1).</summary>
public sealed class KnowledgeDocumentConfiguration : IEntityTypeConfiguration<KnowledgeDocument>
{
    public void Configure(EntityTypeBuilder<KnowledgeDocument> b)
    {
        b.ToTable("KnowledgeDocuments");
        b.HasKey(d => d.Id);
        b.Property(d => d.OrganizationId).IsRequired();
        b.Property(d => d.Title).HasMaxLength(300).IsRequired();
        b.Property(d => d.OriginalFileName).HasMaxLength(500).IsRequired();
        b.Property(d => d.FileType).HasMaxLength(20).IsRequired();
        b.Property(d => d.FileSizeBytes).IsRequired();
        b.Property(d => d.StoragePath).HasMaxLength(1000).IsRequired();
        b.Property(d => d.Language).HasMaxLength(2).IsRequired().HasDefaultValue("ar");
        b.Property(d => d.Version).IsRequired().HasDefaultValue(1);
        b.Property(d => d.LogicalDocumentKey).HasMaxLength(200).IsRequired();
        b.Property(d => d.Status).HasMaxLength(50).IsRequired().HasDefaultValue(KnowledgeDocumentStatuses.Uploaded);
        b.Property(d => d.ChunkCount).IsRequired().HasDefaultValue(0);
        b.Property(d => d.ErrorCode).HasMaxLength(100);
        b.Property(d => d.ErrorMessage).HasColumnType("nvarchar(max)");
        b.Property(d => d.UploadedBy).IsRequired();
        b.Property(d => d.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(d => new { d.OrganizationId, d.LogicalDocumentKey, d.Version }).IsUnique();
        b.HasIndex(d => new { d.OrganizationId, d.Status, d.CreatedAt });
        b.HasIndex(d => new { d.OrganizationId, d.UploadedBy, d.CreatedAt });
        b.HasIndex(d => d.PreviousVersionId);
        b.HasOne(d => d.PreviousVersion).WithMany().HasForeignKey(d => d.PreviousVersionId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(d => d.Chunks).WithOne(c => c.Document).HasForeignKey(c => c.DocumentId).OnDelete(DeleteBehavior.NoAction);
        b.HasCheckConstraint("CK_KnowledgeDocuments_FileType", "[FileType] IN ('PDF','DOCX','TXT','MD','CSV')");
        b.HasCheckConstraint("CK_KnowledgeDocuments_FileSize", "[FileSizeBytes] BETWEEN 1 AND 52428800");
        b.HasCheckConstraint("CK_KnowledgeDocuments_Language", "[Language] IN ('ar','en')");
        b.HasCheckConstraint("CK_KnowledgeDocuments_Status", "[Status] IN ('Uploaded','Processing','Ready','Failed')");
        b.HasCheckConstraint("CK_KnowledgeDocuments_Version", "[Version] > 0");
        b.HasCheckConstraint("CK_KnowledgeDocuments_ChunkCount", "[ChunkCount] >= 0");
    }
}

/// <summary>KnowledgeChunk (docs/database/02-entities.md §9.2). Immutable once embedded.</summary>
public sealed class KnowledgeChunkConfiguration : IEntityTypeConfiguration<KnowledgeChunk>
{
    public void Configure(EntityTypeBuilder<KnowledgeChunk> b)
    {
        b.ToTable("KnowledgeChunks");
        b.HasKey(c => c.Id);
        b.Property(c => c.OrganizationId).IsRequired();
        b.Property(c => c.DocumentId).IsRequired();
        b.Property(c => c.ChunkIndex).IsRequired();
        b.Property(c => c.ChunkText).HasColumnType("nvarchar(max)").IsRequired();
        b.Property(c => c.TokenCount).IsRequired();
        b.Property(c => c.OverlapTokens).IsRequired().HasDefaultValue(200);
        b.Property(c => c.Language).HasMaxLength(2).IsRequired().HasDefaultValue("ar");
        b.Property(c => c.DocumentVersion).IsRequired();
        b.Property(c => c.EmbeddingModel).HasMaxLength(100).IsRequired().HasDefaultValue("nomic-embed-text:latest");
        b.Property(c => c.EmbeddingStatus).HasMaxLength(50).IsRequired().HasDefaultValue(KnowledgeChunkEmbeddingStatuses.Pending);
        b.Property(c => c.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(c => new { c.DocumentId, c.ChunkIndex }).IsUnique();
        b.HasIndex(c => new { c.OrganizationId, c.DocumentId });
        b.HasIndex(c => new { c.OrganizationId, c.EmbeddingStatus });
        b.HasCheckConstraint("CK_KnowledgeChunks_TokenCount", "[TokenCount] > 0");
        b.HasCheckConstraint("CK_KnowledgeChunks_Overlap", "[OverlapTokens] >= 0");
        b.HasCheckConstraint("CK_KnowledgeChunks_Language", "[Language] IN ('ar','en')");
        b.HasCheckConstraint("CK_KnowledgeChunks_EmbeddingStatus", "[EmbeddingStatus] IN ('Pending','Embedded','Failed')");
    }
}

/// <summary>Memory (docs/database/02-entities.md §9.3).</summary>
public sealed class MemoryConfiguration : IEntityTypeConfiguration<Memory>
{
    public void Configure(EntityTypeBuilder<Memory> b)
    {
        b.ToTable("Memories");
        b.HasKey(m => m.Id);
        b.Property(m => m.OrganizationId).IsRequired();
        b.Property(m => m.MemoryType).HasMaxLength(50).IsRequired();
        b.Property(m => m.Scope).HasMaxLength(50).IsRequired().HasDefaultValue(MemoryScopes.Organization);
        b.Property(m => m.Title).HasMaxLength(300);
        b.Property(m => m.ContentText).HasColumnType("nvarchar(max)").IsRequired();
        b.Property(m => m.RelevanceScore).HasColumnType("decimal(10,4)");
        b.Property(m => m.EmbeddingModel).HasMaxLength(100).IsRequired().HasDefaultValue("nomic-embed-text:latest");
        b.Property(m => m.EmbeddingStatus).HasMaxLength(50).IsRequired().HasDefaultValue(KnowledgeChunkEmbeddingStatuses.Pending);
        b.Property(m => m.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(m => new { m.OrganizationId, m.MemoryType, m.CreatedAt });
        b.HasIndex(m => new { m.OrganizationId, m.UserId, m.CreatedAt });
        b.HasIndex(m => new { m.OrganizationId, m.Scope, m.MemoryType });
        b.HasIndex(m => m.ExpiresAt).HasFilter("[ExpiresAt] IS NOT NULL");
        b.HasCheckConstraint("CK_Memories_MemoryType",
            "[MemoryType] IN ('Conversation','Working','LongTerm','Episodic','Semantic','OrgKnowledge')");
        b.HasCheckConstraint("CK_Memories_Scope", "[Scope] IN ('User','Organization')");
        b.HasCheckConstraint("CK_Memories_ScopeUser",
            "([Scope] = 'User' AND [UserId] IS NOT NULL) OR ([Scope] = 'Organization')");
        b.HasCheckConstraint("CK_Memories_EmbeddingStatus", "[EmbeddingStatus] IN ('Pending','Embedded','Failed')");
        b.HasCheckConstraint("CK_Memories_Relevance", "[RelevanceScore] IS NULL OR ([RelevanceScore] >= 0 AND [RelevanceScore] <= 1)");
    }
}

/// <summary>Conversation (contract §11.1).</summary>
public sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> b)
    {
        b.ToTable("Conversations");
        b.HasKey(c => c.Id);
        b.Property(c => c.OrganizationId).IsRequired();
        b.Property(c => c.UserId).IsRequired();
        b.Property(c => c.Title).HasMaxLength(300);
        b.Property(c => c.Language).HasMaxLength(2).IsRequired().HasDefaultValue("ar");
        b.Property(c => c.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(c => new { c.OrganizationId, c.UserId, c.UpdatedAt });
        b.HasIndex(c => new { c.OrganizationId, c.UpdatedAt });
        b.HasMany(c => c.Messages).WithOne(m => m.Conversation).HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.NoAction);
        b.HasCheckConstraint("CK_Conversations_Language", "[Language] IN ('ar','en')");
    }
}

/// <summary>ConversationMessage (contract §11.1).</summary>
public sealed class ConversationMessageConfiguration : IEntityTypeConfiguration<ConversationMessage>
{
    public void Configure(EntityTypeBuilder<ConversationMessage> b)
    {
        b.ToTable("ConversationMessages");
        b.HasKey(m => m.Id);
        b.Property(m => m.OrganizationId).IsRequired();
        b.Property(m => m.ConversationId).IsRequired();
        b.Property(m => m.Role).HasMaxLength(20).IsRequired();
        b.Property(m => m.Content).HasColumnType("nvarchar(max)").IsRequired();
        b.Property(m => m.CitationsJson).HasColumnType("nvarchar(max)");
        b.Property(m => m.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()").IsRequired();
        b.HasIndex(m => new { m.ConversationId, m.CreatedAt });
        b.HasCheckConstraint("CK_ConversationMessages_Role", "[Role] IN ('user','assistant','system')");
    }
}
