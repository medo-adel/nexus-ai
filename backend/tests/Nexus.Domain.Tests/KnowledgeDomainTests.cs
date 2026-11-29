using Xunit;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Memory;

namespace Nexus.Domain.Tests;

/// <summary>Phase 5 domain rules: file types/size, document state machine, memory retention/scope.</summary>
public sealed class KnowledgeDomainTests
{
    [Fact]
    public void FileTypes_FromFileName_MapsExtensions()
    {
        Assert.Equal(KnowledgeFileTypes.Pdf, KnowledgeFileTypes.FromFileName("handbook.PDF"));
        Assert.Equal(KnowledgeFileTypes.Docx, KnowledgeFileTypes.FromFileName("notes.docx"));
        Assert.Equal(KnowledgeFileTypes.Txt, KnowledgeFileTypes.FromFileName("a.txt"));
        Assert.Equal(KnowledgeFileTypes.Md, KnowledgeFileTypes.FromFileName("readme.md"));
        Assert.Equal(KnowledgeFileTypes.Md, KnowledgeFileTypes.FromFileName("readme.markdown"));
        Assert.Equal(KnowledgeFileTypes.Csv, KnowledgeFileTypes.FromFileName("data.csv"));
        Assert.Null(KnowledgeFileTypes.FromFileName("run.exe"));
        Assert.Null(KnowledgeFileTypes.FromFileName("no-extension"));
    }

    [Fact]
    public void FileTypes_MaxSize_Is50MiB()
    {
        Assert.Equal(52_428_800L, KnowledgeFileTypes.MaxFileSizeBytes);
    }

    [Fact]
    public void Document_StateMachine_AllowsOnlyForwardTransitions()
    {
        var document = new KnowledgeDocument { Status = KnowledgeDocumentStatuses.Uploaded };

        Assert.False(document.TryTransitionTo(KnowledgeDocumentStatuses.Ready)); // Must go through Processing.
        Assert.True(document.TryTransitionTo(KnowledgeDocumentStatuses.Processing));
        Assert.True(document.MarkReady(3));
        Assert.Equal(KnowledgeDocumentStatuses.Ready, document.Status);
        Assert.Equal(3, document.ChunkCount);
        Assert.False(document.TryTransitionTo(KnowledgeDocumentStatuses.Processing)); // Ready is terminal.
    }

    [Fact]
    public void Document_Failed_CanRetry_AndMarkReady_ClearsError()
    {
        var document = new KnowledgeDocument { Status = KnowledgeDocumentStatuses.Processing };
        Assert.True(document.MarkFailed(IngestionErrorCodes.ExtractionFailed, "No text found."));
        Assert.Equal(IngestionErrorCodes.ExtractionFailed, document.ErrorCode);

        Assert.True(document.TryTransitionTo(KnowledgeDocumentStatuses.Processing));
        Assert.True(document.MarkReady(1));
        Assert.Null(document.ErrorCode);
        Assert.Null(document.ErrorMessage);
    }

    [Fact]
    public void Document_StatusContractNames_MapReadyToIndexed()
    {
        Assert.Equal("indexed", KnowledgeDocumentStatuses.ToContractName(KnowledgeDocumentStatuses.Ready));
        Assert.Equal("uploaded", KnowledgeDocumentStatuses.ToContractName(KnowledgeDocumentStatuses.Uploaded));
        Assert.Equal("processing", KnowledgeDocumentStatuses.ToContractName(KnowledgeDocumentStatuses.Processing));
        Assert.Equal("failed", KnowledgeDocumentStatuses.ToContractName(KnowledgeDocumentStatuses.Failed));
    }

    [Fact]
    public void MemoryRetention_Conversation_Expires90DaysAfterLastAccess()
    {
        var created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var lastAccess = new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal(lastAccess.AddDays(90), MemoryRetention.ExpiresAt(MemoryTypes.Conversation, created, lastAccess));
        Assert.False(MemoryRetention.IsExpired(MemoryTypes.Conversation, created, lastAccess, lastAccess.AddDays(89)));
        Assert.True(MemoryRetention.IsExpired(MemoryTypes.Conversation, created, lastAccess, lastAccess.AddDays(90)));
    }

    [Fact]
    public void MemoryRetention_Episodic_ExpiresAfterOneYear_LongTermNever()
    {
        var created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(created.AddDays(365), MemoryRetention.ExpiresAt(MemoryTypes.Episodic, created, null));
        Assert.Null(MemoryRetention.ExpiresAt(MemoryTypes.LongTerm, created, null));
        Assert.Null(MemoryRetention.ExpiresAt(MemoryTypes.Semantic, created, null));
        Assert.Null(MemoryRetention.ExpiresAt(MemoryTypes.OrgKnowledge, created, null));
        Assert.False(MemoryRetention.IsExpired(MemoryTypes.LongTerm, created, null, created.AddYears(10)));
    }

    [Fact]
    public void Memory_ValidateScope_EnforcesUserRule()
    {
        var userScoped = new Memory { Scope = MemoryScopes.User, UserId = null };
        Assert.NotNull(userScoped.ValidateScope());

        var userScopedOk = new Memory { Scope = MemoryScopes.User, UserId = Guid.NewGuid() };
        Assert.Null(userScopedOk.ValidateScope());

        var orgScoped = new Memory { Scope = MemoryScopes.Organization, UserId = Guid.NewGuid() };
        Assert.NotNull(orgScoped.ValidateScope());

        var orgScopedOk = new Memory { Scope = MemoryScopes.Organization, UserId = null };
        Assert.Null(orgScopedOk.ValidateScope());
    }
}
