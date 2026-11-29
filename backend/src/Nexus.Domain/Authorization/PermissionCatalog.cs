namespace Nexus.Domain.Authorization;

/// <summary>
/// Role names (docs/api/01-rest-api-contracts.md §3.3). Roles are
/// per-organization; a user has one role per organization in v1.
/// </summary>
public static class RoleNames
{
    public const string Owner = "Owner";
    public const string Admin = "Admin";
    public const string Member = "Member";
    public const string Viewer = "Viewer";

    public static readonly IReadOnlyList<string> All = new[] { Owner, Admin, Member, Viewer };
}

/// <summary>
/// Permission catalog (docs/api/01-rest-api-contracts.md §3.3).
/// Permission strings use "&lt;module&gt;.&lt;action&gt;". The catalog is global
/// seed data; roles (per-org) grant permissions.
/// </summary>
public static class PermissionCatalog
{
    public const string UsersRead = "users.read";
    public const string UsersCreate = "users.create";
    public const string UsersUpdate = "users.update";
    public const string UsersDelete = "users.delete";
    public const string UsersInvite = "users.invite";
    public const string RolesRead = "roles.read";
    public const string RolesAssign = "roles.assign";

    public const string OrganizationsRead = "organizations.read";
    public const string OrganizationsUpdate = "organizations.update";
    public const string OrganizationsDelete = "organizations.delete";
    public const string OrganizationsSettingsUpdate = "organizations.settings.update";

    public const string AgentsRead = "agents.read";
    public const string AgentsCreate = "agents.create";
    public const string AgentsUpdate = "agents.update";
    public const string AgentsDelete = "agents.delete";
    public const string AgentsConfigure = "agents.configure";

    public const string WorkflowsRead = "workflows.read";
    public const string WorkflowsCreate = "workflows.create";
    public const string WorkflowsUpdate = "workflows.update";
    public const string WorkflowsDelete = "workflows.delete";
    public const string WorkflowsExecute = "workflows.execute";
    public const string WorkflowsCancel = "workflows.cancel";

    public const string ExecutionsRead = "executions.read";
    public const string ExecutionsCancel = "executions.cancel";
    public const string ExecutionsRetry = "executions.retry";

    public const string TasksRead = "tasks.read";
    public const string TasksCreate = "tasks.create";
    public const string TasksUpdate = "tasks.update";
    public const string TasksDelete = "tasks.delete";
    public const string TasksAssign = "tasks.assign";

    public const string KnowledgeRead = "knowledge.read";
    public const string KnowledgeUpload = "knowledge.upload";
    public const string KnowledgeDelete = "knowledge.delete";
    public const string KnowledgeAsk = "knowledge.ask";
    public const string KnowledgeVersionsRead = "knowledge.versions.read";

    public const string MemoryRead = "memory.read";
    public const string MemoryDelete = "memory.delete";

    public const string ToolsRead = "tools.read";
    public const string ToolsConfigure = "tools.configure";

    public const string ApprovalsRead = "approvals.read";
    public const string ApprovalsDecide = "approvals.decide";

    public const string MonitoringRead = "monitoring.read";

    public const string BillingRead = "billing.read";
    public const string BillingUpdate = "billing.update";

    /// <summary>Wildcard held by Owner: every permission in the organization.</summary>
    public const string All = "*";

    /// <summary>Every permission code, with its module (docs/database/02-entities.md §5.5).</summary>
    public static readonly IReadOnlyList<(string Code, string Name, string Module)> AllPermissions =
        new[]
        {
            (UsersRead, "Read users", "Identity"),
            (UsersCreate, "Create users", "Identity"),
            (UsersUpdate, "Update users", "Identity"),
            (UsersDelete, "Delete users", "Identity"),
            (UsersInvite, "Invite users", "Identity"),
            (RolesRead, "Read roles", "Identity"),
            (RolesAssign, "Assign roles", "Identity"),
            (OrganizationsRead, "Read organization", "Organizations"),
            (OrganizationsUpdate, "Update organization", "Organizations"),
            (OrganizationsDelete, "Delete organization", "Organizations"),
            (OrganizationsSettingsUpdate, "Update organization settings", "Organizations"),
            (AgentsRead, "Read agents", "Agents"),
            (AgentsCreate, "Create agents", "Agents"),
            (AgentsUpdate, "Update agents", "Agents"),
            (AgentsDelete, "Delete agents", "Agents"),
            (AgentsConfigure, "Configure agents", "Agents"),
            (WorkflowsRead, "Read workflows", "Workflows"),
            (WorkflowsCreate, "Create workflows", "Workflows"),
            (WorkflowsUpdate, "Update workflows", "Workflows"),
            (WorkflowsDelete, "Delete workflows", "Workflows"),
            (WorkflowsExecute, "Execute workflows", "Workflows"),
            (WorkflowsCancel, "Cancel workflows", "Workflows"),
            (ExecutionsRead, "Read executions", "Workflows"),
            (ExecutionsCancel, "Cancel executions", "Workflows"),
            (ExecutionsRetry, "Retry executions", "Workflows"),
            (TasksRead, "Read tasks", "Workflows"),
            (TasksCreate, "Create tasks", "Workflows"),
            (TasksUpdate, "Update tasks", "Workflows"),
            (TasksDelete, "Delete tasks", "Workflows"),
            (TasksAssign, "Assign tasks", "Workflows"),
            (KnowledgeRead, "Read knowledge", "Knowledge"),
            (KnowledgeUpload, "Upload knowledge", "Knowledge"),
            (KnowledgeDelete, "Delete knowledge", "Knowledge"),
            (KnowledgeAsk, "Ask the Knowledge Assistant", "Knowledge"),
            (KnowledgeVersionsRead, "Read knowledge versions", "Knowledge"),
            (MemoryRead, "Read memory", "Memory"),
            (MemoryDelete, "Delete memory", "Memory"),
            (ToolsRead, "Read tools", "Tools"),
            (ToolsConfigure, "Configure tools", "Tools"),
            (ApprovalsRead, "Read approvals", "Approvals"),
            (ApprovalsDecide, "Decide approvals", "Approvals"),
            (MonitoringRead, "Read monitoring", "Monitoring"),
            (BillingRead, "Read billing", "Billing"),
            (BillingUpdate, "Update billing", "Billing"),
        };

    /// <summary>
    /// Default permission set per seeded role (docs/api/01-rest-api-contracts.md
    /// §3.3 + §5.12). Owner holds "*" (everything). Admin holds everything
    /// except organizations.delete. Member can work but cannot manage users,
    /// agents, roles or billing. Viewer is read-only.
    /// </summary>
    public static IReadOnlyList<string> PermissionsForRole(string roleName)
    {
        return roleName switch
        {
            RoleNames.Owner => new[] { All },
            RoleNames.Admin => AllPermissions
                .Select(p => p.Code)
                .Where(c => c != OrganizationsDelete)
                .ToList(),
            RoleNames.Member => new[]
            {
                UsersRead,
                OrganizationsRead,
                WorkflowsRead, WorkflowsExecute,
                ExecutionsRead,
                TasksRead, TasksCreate, TasksUpdate,
                KnowledgeRead, KnowledgeUpload, KnowledgeAsk,
                MemoryRead,
                ApprovalsRead,
            },
            RoleNames.Viewer => new[]
            {
                // NOTE (§5.8): Viewer does NOT hold users.read — a Viewer may
                // read only their own record. users.read is intentionally absent.
                OrganizationsRead,
                AgentsRead,
                WorkflowsRead,
                ExecutionsRead,
                TasksRead,
                KnowledgeRead, KnowledgeVersionsRead,
                MemoryRead,
                ApprovalsRead,
                MonitoringRead,
            },
            _ => Array.Empty<string>(),
        };
    }
}
