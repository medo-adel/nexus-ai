using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Approvals.DTOs;
using Nexus.Application.Common.Helpers;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Messaging;
using Nexus.Domain.Approvals;
using Nexus.Domain.Authorization;
using Nexus.Domain.Executions;
using Nexus.Domain.Workflows;

namespace Nexus.Application.Approvals.Commands;

public sealed record ListApprovalsQuery(
    Guid OrganizationId,
    PaginationRequest Pagination,
    string? StatusFilter,
    Guid? ExecutionIdFilter,
    Guid? CurrentUserId,
    IReadOnlyList<string> CurrentUserRoles)
    : IRequest<Result<PagedResult<ApprovalDto>>>;

public sealed record GetApprovalQuery(Guid OrganizationId, Guid ApprovalId)
    : IRequest<Result<ApprovalDto>>;

public sealed record DecideApprovalCommand(
    Guid OrganizationId,
    Guid ApprovalId,
    string Decision,
    string? Comment,
    string? IdempotencyKey = null,
    Guid? UserId = null,
    IReadOnlyList<string>? UserRoles = null)
    : IRequest<Result<ApprovalDto>>;

public sealed record GetApprovalAuditQuery(Guid OrganizationId, Guid ApprovalId, PaginationRequest Pagination)
    : IRequest<Result<PagedResult<ApprovalAuditDto>>>;

public sealed class DecideApprovalCommandValidator : AbstractValidator<DecideApprovalCommand>
{
    public DecideApprovalCommandValidator()
    {
        RuleFor(x => x.Decision)
            .Must(d => d is ApprovalDecisions.Approve or ApprovalDecisions.Reject or ApprovalDecisions.RequestModification)
            .WithMessage("Decision must be approve, reject or request_modification.");
        RuleFor(x => x.Comment).NotEmpty()
            .When(x => x.Decision is ApprovalDecisions.Reject or ApprovalDecisions.RequestModification)
            .WithMessage("Comment is required for reject and request_modification.");
    }
}

public static class ApprovalMapper
{
    public static ApprovalDto ToDto(Approval approval)
    {
        object? details = null;
        object? artifact = null;
        if (approval.ProposedActionJson is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(approval.ProposedActionJson);
                if (doc.RootElement.TryGetProperty("details", out var d))
                {
                    details = d.Clone();
                }

                if (doc.RootElement.TryGetProperty("artifact", out var a))
                {
                    artifact = a.Clone();
                }
            }
            catch (JsonException)
            {
            }
        }

        return new ApprovalDto(
            approval.Id,
            approval.OrganizationId,
            approval.ExecutionId,
            WorkflowId: null,
            approval.StepId,
            approval.StepName,
            approval.AgentType is null ? null : Domain.Agents.AgentTypes.ToContractName(approval.AgentType),
            ApprovalStatuses.ToContractName(approval.Status),
            approval.RequestedBy,
            approval.CreatedAt,
            approval.ExpiresAt,
            approval.DecidedBy,
            approval.DecidedAt,
            approval.Decision,
            approval.DecisionComment,
            new ApprovalPayloadDto(approval.Summary, details, artifact),
            approval.Decision == ApprovalDecisions.RequestModification
                ? new ApprovalModificationDto(approval.RequestedModification ?? approval.DecisionComment ?? string.Empty, approval.RequestedModification)
                : null,
            approval.ApprovalKind,
            approval.RequiredApprovals,
            approval.ApprovalsReceived);
    }
}

public sealed class ListApprovalsQueryHandler : IRequestHandler<ListApprovalsQuery, Result<PagedResult<ApprovalDto>>>
{
    private readonly IRepository<Approval> _approvals;
    private readonly IRepository<Execution> _executions;

    public ListApprovalsQueryHandler(IRepository<Approval> approvals, IRepository<Execution> executions)
    {
        _approvals = approvals;
        _executions = executions;
    }

    public async Task<Result<PagedResult<ApprovalDto>>> Handle(ListApprovalsQuery request, CancellationToken ct)
    {
        var status = request.StatusFilter is null ? null : request.StatusFilter.ToLowerInvariant() switch
        {
            "pending" => ApprovalStatuses.Pending,
            "approved" => ApprovalStatuses.Approved,
            "rejected" => ApprovalStatuses.Rejected,
            "changes_requested" => ApprovalStatuses.ModificationRequested,
            "expired" => ApprovalStatuses.Expired,
            _ => null,
        };

        // §13.3: a Member sees only approvals for executions they started.
        HashSet<Guid>? ownExecutionIds = null;
        var isApprover = request.CurrentUserRoles.Contains(RoleNames.Owner)
            || request.CurrentUserRoles.Contains(RoleNames.Admin);
        if (!isApprover && request.CurrentUserId is not null)
        {
            var own = await _executions.ListAsync(
                e => e.OrganizationId == request.OrganizationId && e.TriggeredBy == request.CurrentUserId.Value,
                1, 500, cancellationToken: ct);
            ownExecutionIds = own.Items.Select(e => e.Id).ToHashSet();
        }

        var page = await _approvals.ListAsync(
            a => a.OrganizationId == request.OrganizationId
                && (status == null || a.Status == status)
                && (request.ExecutionIdFilter == null || a.ExecutionId == request.ExecutionIdFilter)
                && (ownExecutionIds == null || ownExecutionIds.Contains(a.ExecutionId)),
            request.Pagination.SafePage,
            request.Pagination.SafePageSize,
            orderBy: q => q.OrderByDescending(a => a.CreatedAt),
            cancellationToken: ct);

        return Result<PagedResult<ApprovalDto>>.Success(new PagedResult<ApprovalDto>
        {
            Items = page.Items.Select(ApprovalMapper.ToDto).ToList(),
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        });
    }
}

public sealed class GetApprovalQueryHandler : IRequestHandler<GetApprovalQuery, Result<ApprovalDto>>
{
    private readonly IRepository<Approval> _approvals;

    public GetApprovalQueryHandler(IRepository<Approval> approvals)
    {
        _approvals = approvals;
    }

    public async Task<Result<ApprovalDto>> Handle(GetApprovalQuery request, CancellationToken ct)
    {
        var approval = await _approvals.GetByIdAsync(request.ApprovalId, ct);
        if (approval is null || approval.OrganizationId != request.OrganizationId)
        {
            return Result<ApprovalDto>.NotFound("Approval not found.");
        }

        return Result<ApprovalDto>.Success(ApprovalMapper.ToDto(approval));
    }
}

public sealed class DecideApprovalCommandHandler : IRequestHandler<DecideApprovalCommand, Result<ApprovalDto>>
{
    private readonly IRepository<Approval> _approvals;
    private readonly IRepository<ApprovalHistory> _history;
    private readonly IRepository<Execution> _executions;
    private readonly IRepository<WorkflowDefinition> _definitions;
    private readonly IExecutionCommandPublisher _publisher;
    private readonly IIdempotencyStore _idempotency;
    private readonly IAuditLogWriter _audit;
    private readonly IAiServiceClient _aiService;

    public DecideApprovalCommandHandler(
        IRepository<Approval> approvals,
        IRepository<ApprovalHistory> history,
        IRepository<Execution> executions,
        IRepository<WorkflowDefinition> definitions,
        IExecutionCommandPublisher publisher,
        IIdempotencyStore idempotency,
        IAuditLogWriter audit,
        IAiServiceClient aiService)
    {
        _approvals = approvals;
        _history = history;
        _executions = executions;
        _definitions = definitions;
        _publisher = publisher;
        _idempotency = idempotency;
        _audit = audit;
        _aiService = aiService;
    }


    /// <summary>Phase 8: audit action for a decision, using the contract §14.2 fixed action set (not "approval.decided").</summary>
    private static string AuditActionForDecision(string decision) => decision switch
    {
        ApprovalDecisions.Approve => "approval.approved",
        ApprovalDecisions.Reject => "approval.rejected",
        _ => "approval.modification_requested",
    };

    public async Task<Result<ApprovalDto>> Handle(DecideApprovalCommand request, CancellationToken ct)
    {
        var approval = await _approvals.GetByIdAsync(request.ApprovalId, ct);
        if (approval is null || approval.OrganizationId != request.OrganizationId)
        {
            return Result<ApprovalDto>.NotFound("Approval not found.");
        }

        // Single approver: Owner/Admin only (contract §13.5).
        var roles = request.UserRoles ?? Array.Empty<string>();
        if (!roles.Contains(RoleNames.Owner) && !roles.Contains(RoleNames.Admin))
        {
            return Result<ApprovalDto>.Forbidden("Only the organization Owner or Admin may decide approvals.");
        }

        // Eager expiry (§13.5: 410): the sweeper may not have run yet.
        // The outcome follows the execution's workflow definition.
        if (approval.IsExpired())
        {
            var execution = await _executions.GetByIdAsync(approval.ExecutionId, ct);
            var outcome = await ApprovalExpiry.OutcomeForAsync(_definitions, execution, ct);
            var historyRow = ApprovalExpiry.Expire(approval, execution, outcome);
            _approvals.Update(approval);
            await _history.AddAsync(historyRow, ct);
            if (execution is not null)
            {
                _executions.Update(execution);
            }

            await _publisher.PublishAsync(
                "approval.expired",
                MessagingEnvelope.BuildEvent(
                    "approval.expired", request.OrganizationId, approval.ExecutionId, request.UserId,
                    ApprovalEventData(approval, "expired", null)),
                request.OrganizationId,
                ct: ct);
            await _approvals.SaveChangesAsync(ct);
            // Phase 8 audit completeness (§14.2): the eager-expiry path
            // published approval.expired but wrote no audit row.
            await _audit.WriteAsync(
                "approval.expired", request.OrganizationId, request.UserId,
                entityType: "Approval", entityId: approval.Id,
                detailsJson: JsonSerializer.Serialize(new
                {
                    executionId = approval.ExecutionId,
                    expiredAt = approval.ExpiresAt,
                }),
                cancellationToken: ct);
            return Result<ApprovalDto>.Failure("approval_expired", "The approval expired after 24 hours with no decision.");
        }

        // Idempotency replay (§13.5): same key replays the first decision.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : $"approval-decide:{request.IdempotencyKey}";
        if (idempotencyKey is not null)
        {
            var existing = await _idempotency.GetAsync(idempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.ResourceId == approval.Id && approval.IsDecided)
                {
                    return Result<ApprovalDto>.Success(ApprovalMapper.ToDto(approval));
                }

                return Result<ApprovalDto>.Failure(
                    "idempotency_conflict", "The same Idempotency-Key was used with a different request body.");
            }
        }

        if (approval.IsDecided)
        {
            return Result<ApprovalDto>.Conflict("Approval has already been decided.");
        }

        // Second modification on the same step fails the execution (§13.2).
        var priorModifications = await _history.CountAsync(
            h => h.ApprovalId == approval.Id && h.Action == "ModificationRequested", ct);
        var secondModification = request.Decision == ApprovalDecisions.RequestModification && priorModifications >= 1;

        // ---- Phase 6: two-approver rule (financial / delete steps) ----
        // RequiredApprovals == 2: the approval stays Pending until TWO
        // DISTINCT approvers approve. Distinctness is enforced from the
        // append-only history: the same user approving twice never counts
        // twice (409). The first approval records its history row and
        // increments ApprovalsReceived, but publishes NO approval.approved
        // event, NO approval_resumed command and NO REST resume — the
        // execution stays waiting_approval until the quorum is reached.
        // The audit log shows both decisions (one row per approver).
        // Reject / request_modification are decisive on their own: one is
        // enough, regardless of RequiredApprovals.
        var historyAlreadyRecorded = false;
        if (request.Decision == ApprovalDecisions.Approve && approval.RequiredApprovals > 1)
        {
            var alreadyApproved = await _history.CountAsync(
                h => h.ApprovalId == approval.Id && h.Action == "Approved" && h.ActorId == request.UserId, ct);
            if (alreadyApproved > 0)
            {
                return Result<ApprovalDto>.Conflict("This approver has already approved.");
            }

            await _history.AddAsync(new ApprovalHistory
            {
                OrganizationId = request.OrganizationId,
                ApprovalId = approval.Id,
                ActorId = request.UserId,
                Action = "Approved",
                Comment = request.Comment,
            }, ct);
            historyAlreadyRecorded = true;
            approval.ApprovalsReceived++;
            approval.UpdatedAt = DateTime.UtcNow;

            if (!approval.HasQuorum)
            {
                _approvals.Update(approval);
                await _approvals.SaveChangesAsync(ct);
                await _audit.WriteAsync(
                    AuditActionForDecision(request.Decision), request.OrganizationId, request.UserId,
                    entityType: "Approval", entityId: approval.Id,
                    detailsJson: JsonSerializer.Serialize(new
                    {
                        decision = request.Decision,
                        approvalsReceived = approval.ApprovalsReceived,
                        requiredApprovals = approval.RequiredApprovals,
                        quorumReached = false,
                        executionId = approval.ExecutionId,
                    }),
                    cancellationToken: ct);
                return Result<ApprovalDto>.Success(ApprovalMapper.ToDto(approval));
            }
        }

        approval.Decision = request.Decision;
        approval.DecisionComment = request.Comment;
        approval.DecidedBy = request.UserId;
        approval.DecidedAt = DateTime.UtcNow;
        approval.UpdatedAt = DateTime.UtcNow;
        approval.Status = request.Decision switch
        {
            ApprovalDecisions.Approve => ApprovalStatuses.Approved,
            ApprovalDecisions.Reject => ApprovalStatuses.Rejected,
            _ => ApprovalStatuses.ModificationRequested,
        };
        if (request.Decision == ApprovalDecisions.RequestModification)
        {
            approval.RequestedModification = request.Comment;
        }

        var action = request.Decision switch
        {
            ApprovalDecisions.Approve => "Approved",
            ApprovalDecisions.Reject => "Rejected",
            _ => "ModificationRequested",
        };
        if (!historyAlreadyRecorded)
        {
            await _history.AddAsync(new ApprovalHistory
            {
                OrganizationId = request.OrganizationId,
                ApprovalId = approval.Id,
                ActorId = request.UserId,
                Action = action,
                Comment = request.Comment,
            }, ct);
        }

        _approvals.Update(approval);

        var executionRow = await _executions.GetByIdAsync(approval.ExecutionId, ct);
        var resumeDecision = request.Decision;
        if (request.Decision == ApprovalDecisions.Approve)
        {
            executionRow?.TryTransitionTo(ExecutionStatuses.Running);
            await PublishApprovalEventAsync(request, approval, "approval.approved", ct);
            await PublishResumeCommandAsync(request, approval, "approve", ct);
        }
        else if (request.Decision == ApprovalDecisions.Reject)
        {
            executionRow?.MarkFailed("approval_rejected", request.Comment ?? "The approval was rejected.");
            await PublishApprovalEventAsync(request, approval, "approval.rejected", ct);
            resumeDecision = "reject";
        }
        else if (secondModification)
        {
            // Second modification on the same step: the approval is
            // recorded as changes_requested, but the execution FAILS with
            // approval_rejected (§13.2) — the loop is not unbounded.
            // No resume command: the AI service is told via the REST call
            // below with decision=reject.
            executionRow?.MarkFailed("approval_rejected", "Second modification request on the same step.");
            await PublishApprovalEventAsync(request, approval, "approval.modification_requested", ct);
            resumeDecision = "reject";
        }
        else
        {
            executionRow?.TryTransitionTo(ExecutionStatuses.Running);
            await PublishApprovalEventAsync(request, approval, "approval.modification_requested", ct);
            await PublishResumeCommandAsync(request, approval, "request_modification", ct);
        }

        if (executionRow is not null)
        {
            executionRow.UpdatedAt = DateTime.UtcNow;
            _executions.Update(executionRow);
        }

        await _approvals.SaveChangesAsync(ct);

        if (idempotencyKey is not null)
        {
            await _idempotency.SetAsync(idempotencyKey, new IdempotencyRecord(request.Decision, approval.Id), ct);
        }

        await _audit.WriteAsync(
            AuditActionForDecision(request.Decision), request.OrganizationId, request.UserId,
            entityType: "Approval", entityId: approval.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                decision = request.Decision,
                secondModification,
                approvalsReceived = approval.ApprovalsReceived,
                requiredApprovals = approval.RequiredApprovals,
                quorumReached = approval.HasQuorum,
                executionId = approval.ExecutionId,
            }),
            cancellationToken: ct);

        // Tell the AI service synchronously as well (the command above is
        // the contract path; this REST call reaches a locally running graph
        // even if the broker is down). Failures are logged, not fatal —
        // the command is already queued in the outbox. The approver id +
        // received count let the runner enforce distinctness as
        // defence-in-depth (its in-memory list is lost on restart; the
        // .NET history above is the durable authority).
        _ = await _aiService.ResumeApprovalAsync(
            approval.ExecutionId, approval.Id, resumeDecision, request.Comment,
            approverUserId: request.UserId, approvalsReceivedCount: approval.ApprovalsReceived, ct);

        return Result<ApprovalDto>.Success(ApprovalMapper.ToDto(approval));
    }

    private async System.Threading.Tasks.Task PublishApprovalEventAsync(
        DecideApprovalCommand request, Approval approval, string eventType, CancellationToken ct)
    {
        var status = approval.Status switch
        {
            ApprovalStatuses.Approved => "approved",
            ApprovalStatuses.Rejected => "rejected",
            ApprovalStatuses.ModificationRequested => "changes_requested",
            _ => "pending",
        };
        await _publisher.PublishAsync(
            eventType,
            MessagingEnvelope.BuildEvent(
                eventType, request.OrganizationId, approval.ExecutionId, request.UserId,
                ApprovalEventData(approval, status, request.Decision)),
            request.OrganizationId,
            ct: ct);
    }

    private async System.Threading.Tasks.Task PublishResumeCommandAsync(
        DecideApprovalCommand request, Approval approval, string decision, CancellationToken ct)
    {
        await _publisher.PublishAsync(
            "execution.approval_resumed",
            MessagingEnvelope.BuildCommand(
                "execution.approval_resumed", request.OrganizationId, approval.ExecutionId, request.UserId,
                new Dictionary<string, object?>
                {
                    ["executionId"] = approval.ExecutionId.ToString(),
                    ["approvalId"] = approval.Id.ToString(),
                    ["stepId"] = approval.StepId,
                    ["decision"] = decision,
                    ["comment"] = request.Comment,
                    ["approverUserId"] = request.UserId?.ToString(),
                    ["approvalsReceivedCount"] = approval.ApprovalsReceived,
                    ["modificationRequest"] = decision == "request_modification"
                        ? new Dictionary<string, object?> { ["comment"] = request.Comment }
                        : null,
                }),
            request.OrganizationId,
            exchange: "nexus.commands",
            ct);
    }

    private static Dictionary<string, object?> ApprovalEventData(Approval approval, string status, string? decision)
    {
        return new Dictionary<string, object?>
        {
            ["approvalId"] = approval.Id.ToString(),
            ["executionId"] = approval.ExecutionId.ToString(),
            ["stepId"] = approval.StepId,
            ["status"] = status,
            ["decision"] = decision,
            ["decidedBy"] = approval.DecidedBy?.ToString(),
            ["decidedAt"] = approval.DecidedAt?.ToString("o"),
            ["comment"] = approval.DecisionComment,
            ["modificationRequest"] = approval.RequestedModification is null
                ? null
                : new Dictionary<string, object?> { ["comment"] = approval.RequestedModification },
        };
    }
}

public sealed class GetApprovalAuditQueryHandler : IRequestHandler<GetApprovalAuditQuery, Result<PagedResult<ApprovalAuditDto>>>
{
    private readonly IRepository<Approval> _approvals;
    private readonly IRepository<ApprovalHistory> _history;
    private readonly IRepository<UserRole> _userRoles;
    private readonly IRepository<Role> _roles;

    public GetApprovalAuditQueryHandler(
        IRepository<Approval> approvals,
        IRepository<ApprovalHistory> history,
        IRepository<UserRole> userRoles,
        IRepository<Role> roles)
    {
        _approvals = approvals;
        _history = history;
        _userRoles = userRoles;
        _roles = roles;
    }

    public async Task<Result<PagedResult<ApprovalAuditDto>>> Handle(GetApprovalAuditQuery request, CancellationToken ct)
    {
        var approval = await _approvals.GetByIdAsync(request.ApprovalId, ct);
        if (approval is null || approval.OrganizationId != request.OrganizationId)
        {
            return Result<PagedResult<ApprovalAuditDto>>.NotFound("Approval not found.");
        }

        var page = await _history.ListAsync(
            h => h.ApprovalId == request.ApprovalId,
            request.Pagination.SafePage,
            request.Pagination.SafePageSize,
            orderBy: q => q.OrderBy(h => h.CreatedAt),
            cancellationToken: ct);

        var dtos = new List<ApprovalAuditDto>();
        foreach (var row in page.Items)
        {
            string? actorRole = null;
            if (row.ActorId is null)
            {
                actorRole = "system";
            }
            else
            {
                var userRole = await _userRoles.FirstOrDefaultAsync(
                    ur => ur.OrganizationId == request.OrganizationId && ur.UserId == row.ActorId.Value, ct);
                if (userRole is not null)
                {
                    var role = await _roles.GetByIdAsync(userRole.RoleId, ct);
                    actorRole = role?.Name;
                }
            }

            dtos.Add(new ApprovalAuditDto(
                row.Id, row.ApprovalId, row.ActorId, actorRole,
                MapAction(row.Action), row.Comment, row.CreatedAt));
        }

        return Result<PagedResult<ApprovalAuditDto>>.Success(new PagedResult<ApprovalAuditDto>
        {
            Items = dtos,
            Page = page.Page,
            PageSize = page.PageSize,
            TotalItems = page.TotalItems,
        });
    }

    private static string MapAction(string action) => action switch
    {
        "Created" => "requested",
        "Approved" => "approved",
        "Rejected" => "rejected",
        "ModificationRequested" => "modification_requested",
        "Expired" => "expired",
        _ => action.ToLowerInvariant(),
    };
}
