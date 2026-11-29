using Xunit;
using Nexus.Application.Agents.Commands;
using Nexus.Application.Agents.DTOs;
using Nexus.Application.Approvals.Commands;
using Nexus.Application.Executions.Commands;

namespace Nexus.Application.Tests;

/// <summary>Phase 4 FluentValidation validators: agent upsert, execution start, approval decide, tool configure.</summary>
public sealed class Phase4ValidatorsTests
{
    private static AgentUpsertModel ValidModel(string agentType = "research") => new(
        agentType,
        "Research Agent",
        "Finds things.",
        "Active",
        new AgentLlmDto("ollama", "qwen2.5-coder:7b", 0.2m, 4096),
        new[] { new AgentToolDto("web_search", true), new AgentToolDto("database_readonly", true) },
        new AgentMemoryDto(true, true, false, false, false),
        new AgentLimitsDto(50000, 300, 2, 50),
        new AgentStructuredOutputDto(true, null));

    [Fact]
    public void AgentUpsert_RejectsUnknownAgentType_AndEmbeddingModelAsLlm()
    {
        var validator = new AgentUpsertValidator();

        Assert.False(validator.Validate(ValidModel("not-an-agent")).IsValid);
        Assert.False(validator.Validate(ValidModel() with
        {
            Llm = new AgentLlmDto("ollama", "nomic-embed-text:latest", 0.2m, 4096),
        }).IsValid);
        Assert.True(validator.Validate(ValidModel()).IsValid);
    }

    [Fact]
    public void AgentUpsert_RejectsBadProvider_Temperature_AndUnknownTool()
    {
        var validator = new AgentUpsertValidator();

        Assert.False(validator.Validate(ValidModel() with
        {
            Llm = new AgentLlmDto("openai", "gpt-4", 0.2m, 4096),
        }).IsValid);
        Assert.False(validator.Validate(ValidModel() with
        {
            Llm = new AgentLlmDto("ollama", "qwen2.5-coder:7b", 2.5m, 4096),
        }).IsValid);
        Assert.False(validator.Validate(ValidModel() with
        {
            Tools = new[] { new AgentToolDto("shell_exec", true) },
        }).IsValid);
        Assert.False(validator.Validate(ValidModel() with
        {
            Limits = new AgentLimitsDto(50000, 300, 9, 50),
        }).IsValid);
    }

    [Fact]
    public void StartAdhocExecution_RejectsEmptyTask_BadLanguage_AndBadPriority()
    {
        var validator = new StartAdhocExecutionCommandValidator();
        var orgId = Guid.NewGuid();

        Assert.False(validator.Validate(new StartAdhocExecutionCommand(orgId, "", null, "ar", "normal")).IsValid);
        Assert.False(validator.Validate(new StartAdhocExecutionCommand(orgId, "Do it", null, "fr", "normal")).IsValid);
        Assert.False(validator.Validate(new StartAdhocExecutionCommand(orgId, "Do it", null, "ar", "urgent")).IsValid);
        Assert.True(validator.Validate(new StartAdhocExecutionCommand(orgId, "Do it", null, "ar", "normal")).IsValid);
        Assert.True(validator.Validate(new StartAdhocExecutionCommand(orgId, "Do it", null, "en", "high")).IsValid);
    }

    [Fact]
    public void DecideApproval_RequiresComment_ForReject_AndModification()
    {
        var validator = new DecideApprovalCommandValidator();
        var orgId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();

        Assert.False(validator.Validate(new DecideApprovalCommand(orgId, approvalId, "reject", null)).IsValid);
        Assert.False(validator.Validate(new DecideApprovalCommand(orgId, approvalId, "request_modification", null)).IsValid);
        Assert.False(validator.Validate(new DecideApprovalCommand(orgId, approvalId, "maybe", "ok")).IsValid);
        Assert.True(validator.Validate(new DecideApprovalCommand(orgId, approvalId, "reject", "Not safe.")).IsValid);
        Assert.True(validator.Validate(new DecideApprovalCommand(orgId, approvalId, "request_modification", "Reword it.")).IsValid);
        Assert.True(validator.Validate(new DecideApprovalCommand(orgId, approvalId, "approve", null)).IsValid);
    }

    [Fact]
    public void ConfigureTool_RejectsUnknownTool_AndBadWebSearchConfig()
    {
        var validator = new Nexus.Application.Tools.ConfigureToolCommandValidator();
        var orgId = Guid.NewGuid();

        Assert.False(validator.Validate(new Nexus.Application.Tools.ConfigureToolCommand(orgId, "shell_exec", true, null, null)).IsValid);
        Assert.True(validator.Validate(new Nexus.Application.Tools.ConfigureToolCommand(orgId, "web_search", true, null, null)).IsValid);
    }
}
