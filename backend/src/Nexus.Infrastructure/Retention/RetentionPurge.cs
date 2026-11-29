using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Domain.Approvals;
using Nexus.Domain.Executions;
using Nexus.Domain.Knowledge;
using Nexus.Domain.Memory;
using Nexus.Domain.Monitoring;
using Nexus.Domain.Workflows;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Retention;

/// <summary>
/// Retention options (docs/database/02-entities.md §4).
/// Bound from the <c>Nexus:Retention</c> section, with flat env-var
/// overrides (<c>NEXUS_RETENTION_ENABLED</c>, <c>NEXUS_RETENTION_DRY_RUN</c>,
/// <c>NEXUS_RETENTION_INTERVAL_HOURS</c> — see DependencyInjection).
/// Disabled by default: the first run of a hard-delete job must be a
/// deliberate operator decision, not a surprise after an upgrade.
/// </summary>
public sealed class RetentionOptions
{
    public const string SectionName = "Nexus:Retention";

    /// <summary>When false the hosted service logs and does nothing.</summary>
    public bool Enabled { get; set; }

    /// <summary>When true (the default) the job only counts and logs what it would delete.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Hours between runs. Default 24 (daily).</summary>
    public int IntervalHours { get; set; } = 24;
}

/// <summary>
/// Result of one purge run: per-rule hard-delete counts (or, in dry-run,
/// would-delete counts), plus Qdrant cleanup outcomes.
/// </summary>
public sealed record RetentionPurgeResult(
    IReadOnlyDictionary<string, int> Deleted,
    IReadOnlyDictionary<string, int> QdrantSkipped,
    int QdrantFailures);

/// <summary>
/// The retention purge job (docs/database/02-entities.md §4).
///
/// Runs with NO tenant (background scope): every query uses
/// <c>IgnoreQueryFilters</c> with explicit predicates — the global query
/// filters would otherwise hide every row (no tenant is set). Soft delete
/// hides a row; this job is the ONLY place that hard-deletes one.
///
/// Rules implemented (periods from §4):
///   refresh_tokens: expired or revoked → hard delete.
///   organizations: soft-deleted &gt; 90 days → hard delete with ALL child data.
///   organization_memberships: soft-deleted (Removed) &gt; 1 year → hard delete.
///   users: no active membership and last membership ended &gt; 30 days ago →
///     ANONYMISED (name/email replaced, GUID kept so history still joins),
///     never hard-deleted while referenced by audit history.
///   tasks: completed/cancelled &gt; 2 years → hard delete.
///   executions + steps: terminal &gt; 2 years after completion → hard delete.
///   knowledge_documents: previous versions superseded &gt; 90 days, and
///     soft-deleted documents &gt; 30 days → hard delete (SQL rows + chunks +
///     Qdrant points via the AI service).
///   memories: expired (ExpiresAt, or the MemoryRetention deadlines:
///     conversation 90 days after last access, episodic 1 year) → hard delete.
///   approvals + history: decided/expired &gt; 2 years → hard delete.
///   audit_logs: &gt; 2 years → hard delete (the purge writes one summary
///     audit row AFTER deleting, so the summary itself survives).
///
/// Deliberately NOT implemented (recorded, not silent):
///   - Memory Qdrant points: there is no AI-service endpoint that deletes a
///     memory point, so purged memories leave their vectors behind. The
///     count is reported as <c>memoryQdrantPointsNotDeleted</c>; an
///     AI-service memory-delete endpoint is the follow-up.
///   - execution_steps input/output truncation (entities §10 note): the
///     chosen limit is 32,768 characters, but truncating mid-JSON would
///     corrupt stored step output, so no truncation is applied here.
///   - Outbox messages: §4 sets no retention for them; they are not purged.
/// </summary>
public static class RetentionPurge
{
    /// <summary>
    /// Runs every rule once. <paramref name="deleteQdrantPoints"/> deletes
    /// one document version's Qdrant points (orgId, documentId, version) and
    /// returns false on failure; when null, Qdrant cleanup is skipped and
    /// counted (used by tests). A version whose Qdrant delete FAILS keeps
    /// its SQL rows so the next run retries it — never half-purge a version.
    /// </summary>
    public static async Task<RetentionPurgeResult> RunAsync(
        NexusDbContext context,
        DateTime now,
        bool dryRun,
        ILogger logger,
        Func<Guid, Guid, int, CancellationToken, Task<bool>>? deleteQdrantPoints,
        CancellationToken ct)
    {
        var deleted = new Dictionary<string, int>();
        var qdrantSkipped = new Dictionary<string, int>();
        var qdrantFailures = 0;

        void Count(string rule, int n)
        {
            if (n > 0)
            {
                deleted[rule] = deleted.GetValueOrDefault(rule) + n;
            }
        }

        // ---- refresh tokens: expired or revoked ----
        var tokens = await context.RefreshTokens.IgnoreQueryFilters()
            .Where(t => t.ExpiresAt <= now || t.RevokedAt != null || t.IsDeleted)
            .ToListAsync(ct);
        Count("refresh_tokens", await DeleteAsync(context, tokens, dryRun, ct));

        // ---- memberships: removed > 1 year ago (DeletedAt is the end date:
        //      removal sets Status=Removed, IsDeleted=true, DeletedAt=now) ----
        var memberships = await context.OrganizationMemberships.IgnoreQueryFilters()
            .Where(m => m.IsDeleted && m.DeletedAt != null && m.DeletedAt <= now.AddYears(-1))
            .ToListAsync(ct);
        Count("organization_memberships", await DeleteAsync(context, memberships, dryRun, ct));

        // ---- users: anonymise (never hard-delete) ----
        var anonymised = await AnonymiseUsersAsync(context, now, dryRun, ct);
        Count("users_anonymised", anonymised);

        // ---- tasks: completed/cancelled > 2 years ----
        var tasks = await context.Tasks.IgnoreQueryFilters()
            .Where(t => (t.Status == TaskStatuses.Completed || t.Status == TaskStatuses.Cancelled)
                && (t.CompletedAt ?? t.UpdatedAt ?? t.CreatedAt) <= now.AddYears(-2))
            .ToListAsync(ct);
        Count("tasks", await DeleteAsync(context, tasks, dryRun, ct));

        // ---- executions + steps: terminal > 2 years after completion ----
        var executions = await context.Executions.IgnoreQueryFilters()
            .Where(e => ExecutionStatuses.IsTerminal(e.Status)
                && (e.CompletedAt ?? e.UpdatedAt ?? e.CreatedAt) <= now.AddYears(-2))
            .ToListAsync(ct);
        if (executions.Count > 0)
        {
            var executionIds = executions.Select(e => e.Id).ToList();
            var steps = await context.ExecutionSteps.IgnoreQueryFilters()
                .Where(s => executionIds.Contains(s.ExecutionId))
                .ToListAsync(ct);
            Count("execution_steps", await DeleteAsync(context, steps, dryRun, ct));
            Count("executions", await DeleteAsync(context, executions, dryRun, ct));
        }

        // ---- approvals + history: decided/expired > 2 years ----
        var approvals = await context.Approvals.IgnoreQueryFilters()
            .Where(a => a.Status != ApprovalStatuses.Pending
                && (a.DecidedAt ?? a.UpdatedAt ?? a.CreatedAt) <= now.AddYears(-2))
            .ToListAsync(ct);
        if (approvals.Count > 0)
        {
            var approvalIds = approvals.Select(a => a.Id).ToList();
            var history = await context.ApprovalHistory.IgnoreQueryFilters()
                .Where(h => approvalIds.Contains(h.ApprovalId))
                .ToListAsync(ct);
            Count("approval_history", await DeleteAsync(context, history, dryRun, ct));
            Count("approvals", await DeleteAsync(context, approvals, dryRun, ct));
        }

        // ---- knowledge documents: superseded versions > 90d + soft-deleted > 30d ----
        var (docsDeleted, chunksDeleted, failures, skipped) = await PurgeKnowledgeDocumentsAsync(
            context, now, dryRun, deleteQdrantPoints, logger, ct);
        Count("knowledge_documents", docsDeleted);
        Count("knowledge_chunks", chunksDeleted);
        qdrantFailures += failures;
        if (skipped > 0)
        {
            qdrantSkipped["knowledge_documents"] = skipped;
        }

        // ---- memories: expired ----
        var memories = await context.Memories.IgnoreQueryFilters().ToListAsync(ct);
        var expiredMemories = memories
            .Where(m => (m.ExpiresAt != null && m.ExpiresAt <= now)
                || MemoryRetention.IsExpired(m.MemoryType, m.CreatedAt, m.LastAccessedAt, now))
            .ToList();
        Count("memories", await DeleteAsync(context, expiredMemories, dryRun, ct));
        if (expiredMemories.Count > 0)
        {
            // No AI-service endpoint deletes a memory Qdrant point (see class
            // doc): the vectors stay behind. Counted, not hidden.
            qdrantSkipped["memories"] = expiredMemories.Count;
            logger.LogWarning(
                "Retention purge deleted {Count} memory SQL rows but their Qdrant points were NOT deleted (no memory-delete endpoint exists yet).",
                expiredMemories.Count);
        }

        // ---- conversations: last activity > 90 days ----
        var conversations = await context.Conversations.IgnoreQueryFilters().ToListAsync(ct);
        var staleConversations = new List<Domain.Memory.Conversation>();
        foreach (var conversation in conversations)
        {
            var lastMessage = await context.ConversationMessages.IgnoreQueryFilters()
                .Where(m => m.ConversationId == conversation.Id)
                .MaxAsync(m => (DateTime?)m.CreatedAt, ct);
            var lastActivity = lastMessage ?? conversation.UpdatedAt ?? conversation.CreatedAt;
            if (lastActivity <= now.AddDays(-MemoryRetention.ConversationRetentionDays))
            {
                staleConversations.Add(conversation);
            }
        }
        if (staleConversations.Count > 0)
        {
            var conversationIds = staleConversations.Select(c => c.Id).ToList();
            var messages = await context.ConversationMessages.IgnoreQueryFilters()
                .Where(m => conversationIds.Contains(m.ConversationId))
                .ToListAsync(ct);
            Count("conversation_messages", await DeleteAsync(context, messages, dryRun, ct));
            Count("conversations", await DeleteAsync(context, staleConversations, dryRun, ct));
        }

        // ---- audit logs: > 2 years (the summary row below is written after,
        //      so it survives this purge) ----
        var auditLogs = await context.AuditLogs.IgnoreQueryFilters()
            .Where(a => a.CreatedAt <= now.AddYears(-2))
            .ToListAsync(ct);
        Count("audit_logs", await DeleteAsync(context, auditLogs, dryRun, ct));

        // ---- organizations: soft-deleted > 90 days, with ALL child data ----
        var orgs = await context.Organizations.IgnoreQueryFilters()
            .Where(o => o.IsDeleted && o.DeletedAt != null && o.DeletedAt <= now.AddDays(-90))
            .ToListAsync(ct);
        foreach (var org in orgs)
        {
            try
            {
                var childCounts = await DeleteOrganizationDataAsync(context, org.Id, dryRun, ct);
                foreach (var (rule, n) in childCounts)
                {
                    Count(rule, n);
                }
                Count("organizations", await DeleteAsync(context, new[] { org }, dryRun, ct));
            }
            catch (Exception ex)
            {
                // One org's purge must not abort the whole run.
                logger.LogError(ex, "Retention purge failed for organization {OrganizationId}; skipping it this run.", org.Id);
            }
        }

        await context.SaveChangesAsync(ct);

        // Summary audit row (append-only, written AFTER the audit-log purge).
        // Platform event: OrganizationId null, actor system.
        if (!dryRun && deleted.Values.Sum() > 0)
        {
            context.AuditLogs.Add(new AuditLog
            {
                OrganizationId = null,
                UserId = null,
                EventType = "retention.purge",
                EntityType = "RetentionPurge",
                EntityId = null,
                DetailsJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    deleted,
                    qdrantFailures,
                    qdrantSkipped,
                    at = now,
                }),
            });
            await context.SaveChangesAsync(ct);
        }

        logger.LogInformation(
            "Retention purge run complete (dryRun={DryRun}): {Deleted}",
            dryRun, string.Join(", ", deleted.Select(kv => $"{kv.Key}={kv.Value}")));
        return new RetentionPurgeResult(deleted, qdrantSkipped, qdrantFailures);
    }

    private static async Task<int> DeleteAsync<T>(NexusDbContext context, IReadOnlyList<T> rows, bool dryRun, CancellationToken ct)
        where T : class
    {
        if (rows.Count == 0)
        {
            return 0;
        }

        if (!dryRun)
        {
            context.RemoveRange(rows);
            await context.SaveChangesAsync(ct);
        }

        return rows.Count;
    }

    /// <summary>Anonymises users with no active membership whose last membership ended &gt; 30 days ago (or who never had one and were created &gt; 30 days ago). Never hard-deletes.</summary>
    private static async Task<int> AnonymiseUsersAsync(NexusDbContext context, DateTime now, bool dryRun, CancellationToken ct)
    {
        var users = await context.Users.IgnoreQueryFilters().ToListAsync(ct);
        var memberships = await context.OrganizationMemberships.IgnoreQueryFilters().ToListAsync(ct);
        var count = 0;
        foreach (var user in users)
        {
            if (user.Email.StartsWith("anonymised-", StringComparison.OrdinalIgnoreCase))
            {
                continue; // Already anonymised.
            }

            var userMemberships = memberships.Where(m => m.UserId == user.Id).ToList();
            if (userMemberships.Any(m => !m.IsDeleted))
            {
                continue; // Still a member somewhere.
            }

            var lastEnd = userMemberships
                .Where(m => m.DeletedAt != null)
                .Select(m => m.DeletedAt!.Value)
                .DefaultIfEmpty(user.CreatedAt)
                .Max();
            if (lastEnd > now.AddDays(-30))
            {
                continue;
            }

            if (!dryRun)
            {
                user.FullName = "Anonymised user";
                user.Email = $"anonymised-{user.Id:N}@invalid";
                user.IsActive = false;
                user.UpdatedAt = now;
                context.Users.Update(user);
            }

            count++;
        }

        if (count > 0 && !dryRun)
        {
            await context.SaveChangesAsync(ct);
        }

        return count;
    }

    /// <summary>
    /// Knowledge-document purge. A version is purged when it was superseded
    /// &gt; 90 days ago (a newer version's CreatedAt is the supersede date)
    /// or when the whole logical document was soft-deleted &gt; 30 days ago.
    /// Qdrant points are deleted FIRST per version; a Qdrant failure keeps
    /// the SQL rows so the next run retries.
    /// </summary>
    private static async Task<(int Docs, int Chunks, int QdrantFailures, int QdrantSkipped)> PurgeKnowledgeDocumentsAsync(
        NexusDbContext context,
        DateTime now,
        bool dryRun,
        Func<Guid, Guid, int, CancellationToken, Task<bool>>? deleteQdrantPoints,
        ILogger logger,
        CancellationToken ct)
    {
        var documents = await context.KnowledgeDocuments.IgnoreQueryFilters().ToListAsync(ct);
        var toPurge = new Dictionary<Guid, Domain.Knowledge.KnowledgeDocument>();

        foreach (var doc in documents)
        {
            var successors = documents.Where(d => d.PreviousVersionId == doc.Id).ToList();
            var supersededAt = successors.Count > 0 ? successors.Min(d => d.CreatedAt) : (DateTime?)null;
            var supersededExpired = supersededAt != null && supersededAt <= now.AddDays(-90);
            var deletedExpired = doc.IsDeleted && doc.DeletedAt != null && doc.DeletedAt <= now.AddDays(-30);
            if (supersededExpired || deletedExpired)
            {
                toPurge[doc.Id] = doc;
            }
        }

        if (toPurge.Count == 0)
        {
            return (0, 0, 0, 0);
        }

        var purgeable = new List<Domain.Knowledge.KnowledgeDocument>();
        var failures = 0;
        var skipped = 0;
        foreach (var doc in toPurge.Values)
        {
            if (dryRun)
            {
                purgeable.Add(doc);
                continue;
            }

            if (deleteQdrantPoints is null)
            {
                skipped++;
                purgeable.Add(doc);
                continue;
            }

            var ok = false;
            try
            {
                ok = await deleteQdrantPoints(doc.OrganizationId, doc.Id, doc.Version, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Retention purge: Qdrant delete failed for document {DocumentId} v{Version}.", doc.Id, doc.Version);
            }

            if (ok)
            {
                purgeable.Add(doc);
            }
            else
            {
                failures++;
                logger.LogWarning(
                    "Retention purge: keeping SQL rows for document {DocumentId} v{Version} because its Qdrant points could not be deleted; will retry next run.",
                    doc.Id, doc.Version);
            }
        }

        var chunks = await context.KnowledgeChunks.IgnoreQueryFilters()
            .Where(c => purgeable.Select(d => d.Id).Contains(c.DocumentId))
            .ToListAsync(ct);
        var chunksDeleted = await DeleteAsync(context, chunks, dryRun, ct);
        var docsDeleted = await DeleteAsync(context, purgeable, dryRun, ct);
        return (docsDeleted, chunksDeleted, failures, skipped);
    }

    /// <summary>Deletes every child row of one soft-deleted organisation (children first, org row last — no DB cascade from organizations).</summary>
    private static async Task<Dictionary<string, int>> DeleteOrganizationDataAsync(
        NexusDbContext context, Guid organizationId, bool dryRun, CancellationToken ct)
    {
        var counts = new Dictionary<string, int>();
        async Task<int> DeleteWhere<T>(System.Linq.Expressions.Expression<Func<T, bool>> predicate, string rule)
            where T : class
        {
            var rows = await context.Set<T>().IgnoreQueryFilters().Where(predicate).ToListAsync(ct);
            var n = await DeleteAsync(context, rows, dryRun, ct);
            if (n > 0)
            {
                counts[rule] = n;
            }

            return n;
        }

        await DeleteWhere<Domain.Executions.ExecutionStep>(s => s.OrganizationId == organizationId, "execution_steps");
        await DeleteWhere<Domain.Executions.Execution>(e => e.OrganizationId == organizationId, "executions");
        await DeleteWhere<Domain.Approvals.ApprovalHistory>(h => h.OrganizationId == organizationId, "approval_history");
        await DeleteWhere<Domain.Approvals.Approval>(a => a.OrganizationId == organizationId, "approvals");
        await DeleteWhere<Domain.Workflows.Task>(t => t.OrganizationId == organizationId, "tasks");
        await DeleteWhere<Domain.Workflows.Workflow>(w => w.OrganizationId == organizationId, "workflows");
        await DeleteWhere<Domain.Workflows.WorkflowDefinition>(d => d.OrganizationId == organizationId, "workflow_definitions");
        await DeleteWhere<Domain.Knowledge.KnowledgeChunk>(c => c.OrganizationId == organizationId, "knowledge_chunks");
        await DeleteWhere<Domain.Knowledge.KnowledgeDocument>(d => d.OrganizationId == organizationId, "knowledge_documents");
        await DeleteWhere<Domain.Memory.Memory>(m => m.OrganizationId == organizationId, "memories");
        await DeleteWhere<Domain.Memory.ConversationMessage>(m => m.OrganizationId == organizationId, "conversation_messages");
        await DeleteWhere<Domain.Memory.Conversation>(c => c.OrganizationId == organizationId, "conversations");
        await DeleteWhere<Domain.Agents.AgentConfig>(c => c.OrganizationId == organizationId, "agent_configs");
        await DeleteWhere<Domain.Agents.ToolPermission>(p => p.OrganizationId == organizationId, "tool_permissions");
        await DeleteWhere<Domain.Agents.Agent>(a => a.OrganizationId == organizationId, "agents");
        await DeleteWhere<Domain.Agents.OrganizationToolSetting>(s => s.OrganizationId == organizationId, "organization_tool_settings");
        await DeleteWhere<Domain.Authorization.UserRole>(r => r.OrganizationId == organizationId, "user_roles");
        var roleIds = await context.Roles.IgnoreQueryFilters()
            .Where(r => r.OrganizationId == organizationId).Select(r => r.Id).ToListAsync(ct);
        await DeleteWhere<Domain.Authorization.RolePermission>(rp => roleIds.Contains(rp.RoleId), "role_permissions");
        await DeleteWhere<Domain.Authorization.Role>(r => r.OrganizationId == organizationId, "roles");
        await DeleteWhere<Domain.Organizations.OrganizationMembership>(m => m.OrganizationId == organizationId, "organization_memberships");
        await DeleteWhere<Domain.Messaging.OutboxMessage>(o => o.OrganizationId == organizationId, "outbox_messages");
        await DeleteWhere<AuditLog>(a => a.OrganizationId == organizationId, "audit_logs");
        return counts;
    }
}
