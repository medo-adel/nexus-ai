using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Common.Services;
using Nexus.Application.Messaging;
using Nexus.Domain.Authorization;
using Nexus.Domain.Executions;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Memory;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Knowledge.Commands;

/// <summary>
/// Ask the Company Knowledge Assistant (contract §10.5). Creates an
/// execution of the built-in knowledge workflow and returns 202 with
/// executionId + conversationId; the answer (with citations) lands in
/// the completed execution output and in the conversation.
/// </summary>
public sealed record AskKnowledgeCommand(
    Guid OrganizationId,
    Guid UserId,
    string Question,
    string? Language,
    IReadOnlyList<Guid>? DocumentIds,
    int? TopK,
    Guid? ConversationId,
    string? IdempotencyKey) : IRequest<Result<AskKnowledgeAcceptedDto>>;

public sealed class AskKnowledgeCommandValidator : AbstractValidator<AskKnowledgeCommand>
{
    public AskKnowledgeCommandValidator()
    {
        RuleFor(x => x.Question)
            .NotEmpty().WithErrorCode("validation_failed").WithMessage("Question is required.")
            .MaximumLength(5000).WithErrorCode("validation_failed");
        RuleFor(x => x.Language)
            .Must(lang => lang is null || lang is "ar" or "en")
            .WithErrorCode("validation_failed").WithMessage("Language must be 'ar' or 'en'.");
        RuleFor(x => x.TopK)
            .Must(topK => topK is null || (topK >= 1 && topK <= 20))
            .WithErrorCode("validation_failed").WithMessage("TopK must be between 1 and 20.");
    }
}

public sealed class AskKnowledgeCommandHandler
    : IRequestHandler<AskKnowledgeCommand, Result<AskKnowledgeAcceptedDto>>
{
    private readonly IRepository<Organization> _organizations;
    private readonly IRepository<KnowledgeDocument> _documents;
    private readonly IRepository<Conversation> _conversations;
    private readonly IRepository<ConversationMessage> _messages;
    private readonly IRepository<Execution> _executions;
    private readonly IAgentConfigSnapshotBuilder _snapshotBuilder;
    private readonly IExecutionCommandPublisher _publisher;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAuditLogWriter _audit;
    private readonly IOrgAccessService _orgAccess;

    public AskKnowledgeCommandHandler(
        IRepository<Organization> organizations,
        IRepository<KnowledgeDocument> documents,
        IRepository<Conversation> conversations,
        IRepository<ConversationMessage> messages,
        IRepository<Execution> executions,
        IAgentConfigSnapshotBuilder snapshotBuilder,
        IExecutionCommandPublisher publisher,
        IIdempotencyStore idempotency,
        IAuditLogWriter audit,
        IOrgAccessService orgAccess)
    {
        _organizations = organizations;
        _documents = documents;
        _conversations = conversations;
        _messages = messages;
        _executions = executions;
        _snapshotBuilder = snapshotBuilder;
        _publisher = publisher;
        _idempotency = idempotency;
        _audit = audit;
        _orgAccess = orgAccess;
    }

    public async Task<Result<AskKnowledgeAcceptedDto>> Handle(
        AskKnowledgeCommand request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<AskKnowledgeAcceptedDto>.NotFound("Organization not found.");
        }

        var language = request.Language ?? organization.DefaultLanguage ?? "ar";
        var topK = request.TopK ?? 5;

        // Idempotency replay (§3.8): same key + same body -> the same execution.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"knowledge-ask:{request.IdempotencyKey}";
        var bodyHash = HashHelper.Sha256Hex(
            $"{request.OrganizationId}|{request.Question}|{language}|{topK}|" +
            $"{(request.DocumentIds is null ? "*" : string.Join(",", request.DocumentIds.OrderBy(id => id)))}|" +
            $"{request.ConversationId}");
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.BodyHash != bodyHash)
                {
                    return Result<AskKnowledgeAcceptedDto>.Failure(
                        "idempotency_conflict", "Idempotency-Key was already used with a different request body.");
                }

                var replay = await _executions.GetByIdAsync(existing.ResourceId, ct);
                if (replay is not null)
                {
                    var replayConversationId = ConversationIdFromInput(replay.InputJson);
                    if (replayConversationId is not null)
                    {
                        return Result<AskKnowledgeAcceptedDto>.Success(new AskKnowledgeAcceptedDto(
                            replay.Id,
                            replayConversationId.Value,
                            ExecutionStatuses.ToContractName(replay.Status),
                            replay.CreatedAt));
                    }
                }
            }
        }

        // documentIds must all belong to this org (§10.5: 404 for foreign ids).
        var documentIds = request.DocumentIds;
        if (documentIds is { Count: > 0 })
        {
            foreach (var documentId in documentIds)
            {
                var document = await _documents.GetByIdAsync(documentId, ct);
                if (document is null)
                {
                    return Result<AskKnowledgeAcceptedDto>.NotFound("Document not found.");
                }
            }
        }

        // 422 when there is no indexed document in scope (§10.5).
        var scopedIds = documentIds is { Count: > 0 } ? documentIds.ToHashSet() : null;
        var readyCount = scopedIds is null
            ? await _documents.CountAsync(
                d => d.OrganizationId == request.OrganizationId
                    && d.Status == KnowledgeDocumentStatuses.Ready,
                ct)
            : await _documents.CountAsync(
                d => d.OrganizationId == request.OrganizationId
                    && d.Status == KnowledgeDocumentStatuses.Ready
                    && scopedIds.Contains(d.Id),
                ct);
        if (readyCount == 0)
        {
            return Result<AskKnowledgeAcceptedDto>.Failure(
                "unprocessable",
                "No indexed documents are available to answer from. Upload a document and wait until it is indexed.");
        }

        // Conversation: continue the given one (owner or Admin/Owner only)
        // or start a new one for this user.
        Conversation conversation;
        if (request.ConversationId is not null)
        {
            var existingConversation = await _conversations.GetByIdAsync(request.ConversationId.Value, ct);
            if (existingConversation is null)
            {
                return Result<AskKnowledgeAcceptedDto>.NotFound("Conversation not found.");
            }

            var roleNames = await _orgAccess.GetRoleNamesAsync(request.UserId, request.OrganizationId, ct);
            var canAccessAll = roleNames.Contains(RoleNames.Owner) || roleNames.Contains(RoleNames.Admin);
            if (existingConversation.UserId != request.UserId && !canAccessAll)
            {
                return Result<AskKnowledgeAcceptedDto>.Forbidden("You do not own this conversation.");
            }

            conversation = existingConversation;
        }
        else
        {
            conversation = new Conversation
            {
                OrganizationId = request.OrganizationId,
                UserId = request.UserId,
                Title = request.Question.Length > 100 ? request.Question[..100] : request.Question,
                Language = language,
                CreatedBy = request.UserId,
            };
            await _conversations.AddAsync(conversation, ct);
        }

        var input = new Dictionary<string, object?>
        {
            ["knowledge_question"] = true,
            ["question"] = request.Question,
            ["language"] = language,
            ["documentIds"] = documentIds?.Select(id => id.ToString()).ToList(),
            ["topK"] = topK,
            ["conversationId"] = conversation.Id.ToString(),
        };
        var agentConfigs = await _snapshotBuilder.BuildAsync(request.OrganizationId, ct);

        var execution = new Execution
        {
            OrganizationId = request.OrganizationId,
            TriggeredBy = request.UserId,
            TriggerType = "Manual",
            ClientRequestId = request.IdempotencyKey,
            Status = ExecutionStatuses.Pending,
            InputJson = JsonSerializer.Serialize(input),
            CreatedBy = request.UserId,
        };
        await _executions.AddAsync(execution, ct);

        await _messages.AddAsync(new ConversationMessage
        {
            OrganizationId = request.OrganizationId,
            ConversationId = conversation.Id,
            Role = "user",
            Content = request.Question,
            ExecutionId = execution.Id,
            CreatedAt = DateTime.UtcNow,
        }, ct);
        conversation.UpdatedAt = DateTime.UtcNow;

        var commandData = new Dictionary<string, object?>
        {
            ["executionId"] = execution.Id.ToString(),
            ["task"] = request.Question,
            ["input"] = input,
            ["priority"] = "normal",
            ["language"] = language,
            ["agentConfigs"] = agentConfigs,
        };
        await _publisher.PublishAsync(
            "execution.start",
            MessagingEnvelope.BuildCommand(
                "execution.start", request.OrganizationId, execution.Id, request.UserId,
                commandData, idempotencyKey: request.IdempotencyKey),
            request.OrganizationId,
            exchange: "nexus.commands",
            ct);
        await _publisher.PublishAsync(
            "execution.started",
            MessagingEnvelope.BuildEvent(
                "execution.started", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?>
                {
                    ["executionId"] = execution.Id.ToString(),
                    ["workflowId"] = null,
                    ["workflowVersion"] = null,
                    ["workflowName"] = "knowledge",
                    ["userId"] = request.UserId.ToString(),
                    ["status"] = "queued",
                    ["priority"] = "normal",
                    ["input"] = input,
                }),
            request.OrganizationId,
            ct: ct);
        await _publisher.PublishAsync(
            "knowledge.asked",
            MessagingEnvelope.BuildEvent(
                "knowledge.asked", request.OrganizationId, execution.Id, request.UserId,
                new Dictionary<string, object?>
                {
                    ["executionId"] = execution.Id.ToString(),
                    ["conversationId"] = conversation.Id.ToString(),
                    ["question"] = request.Question,
                    ["documentIds"] = documentIds?.Select(id => id.ToString()).ToList(),
                }),
            request.OrganizationId,
            ct: ct);

        await _executions.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(bodyHash, execution.Id), ct);
        }

        await _audit.WriteAsync(
            "knowledge.asked", request.OrganizationId, request.UserId,
            entityType: "Execution", entityId: execution.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                conversationId = conversation.Id,
                question = request.Question,
                documentIds,
                topK,
            }),
            cancellationToken: ct);

        return Result<AskKnowledgeAcceptedDto>.Success(new AskKnowledgeAcceptedDto(
            execution.Id,
            conversation.Id,
            ExecutionStatuses.ToContractName(execution.Status),
            execution.CreatedAt));
    }

    private static Guid? ConversationIdFromInput(string? inputJson)
    {
        if (string.IsNullOrWhiteSpace(inputJson))
        {
            return null;
        }

        try
        {
            using var input = JsonDocument.Parse(inputJson);
            if (input.RootElement.ValueKind == JsonValueKind.Object
                && input.RootElement.TryGetProperty("conversationId", out var cid)
                && Guid.TryParse(cid.GetString(), out var parsed))
            {
                return parsed;
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }
}
