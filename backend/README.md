# NEXUS AI — Backend (.NET 10, ASP.NET Core Web API)

Phase 3: Identity / Multi-Tenancy. Phase 4: Agent Engine (LangGraph +
.NET agent/execution/approval APIs). Phase 5: Memory / RAG (Company
Knowledge Assistant). Phase 6: Workflow Engine (reusable durable
workflows, two-approver approvals, checkpoint-resume retry). Clean
Architecture: `Nexus.Api`
(presentation) / `Nexus.Application` (CQRS) / `Nexus.Domain` (entities) /
`Nexus.Infrastructure` (implementations). See
`docs/architecture/01-architecture-proposal.md` and
`docs/architecture/02-folder-structure.md` in the repo root.

## What is built (Phase 6 — Workflow Engine)

- **Domain**: `WorkflowDefinition` (versioned; `Status` draft|active|
  archived — DEVIATION from entities §7.1 `is_active` bit, see ADR-012;
  `DefinitionJson`, `MaxDurationSeconds`, `MaxIterations`,
  `OnApprovalExpired` Cancel|Pause, `RequiresApproval`),
  `Workflow` (instance: Active|Paused|Disabled; `ScheduleCron` is a
  STORED FIELD ONLY — no scheduler in Phase 6), `Task`
  (Open|InProgress|WaitingApproval|Completed|Cancelled; re-open is
  completed → open only). `WorkflowStructure` — pure structural
  validation mirroring the Python validator (unknown agent, duplicate
  step id, unknown dependency, cycle, sequential-mode mismatch,
  two-approvers-without-financial/delete kind). `Approval` extended:
  `RequiredApprovals` (1..2), `ApprovalsReceived`, `ApprovalKind`
  (standard|financial|delete). `Execution` now allows
  WaitingApproval → Paused (Pause expiry outcome). Migration
  `20261129_Phase6WorkflowEngine` (3 tables + 3 Approval columns,
  hand-written — verify with `dotnet ef` on Mohamed's device).
- **Application**: MediatR commands/queries + FluentValidation + DTOs
  for workflow definitions (list latest-version-per-family / create 201
  / get `?version=` / PUT creates a new version row / PATCH
  name-description-status only / delete 409 when running executions /
  execute 202 with `Idempotency-Key`; 422 `unprocessable` for unknown
  agentId, non-active agent, cycle, unknown dependency, mode mismatch)
  and tasks (CRUD + assign 404 for non-member). Execute publishes
  `execution.start` with the full `workflowDefinition` JSON so the AI
  service builds the graph from it. Retry is now checkpoint-resume
  (ADR-012): `RetryFromCheckpointAsync` first, from-start fallback only
  when the checkpoint retry reports false AND the AI record is not
  already running; audit records `retryFrom`. Two-approver decide:
  first approval stays `pending` (no event/command/REST resume), same
  user twice → 409, second distinct approver completes it; reject /
  modification are decisive alone. Approval expiry follows the
  definition's `on_approval_expired` (Cancel → fail `approval_expired`;
  Pause → execution Paused; resuming a Pause-expired execution is NOT
  supported). `IAiServiceClient` gained `RetryFromCheckpointAsync` +
  `ExpireApprovalAsync`; `ResumeApprovalAsync` takes approver id +
  received count. `ExecutionEventApplier` reads `requiredApprovals` /
  `approvalKind` from `approval.requested`.
- **Infrastructure**: `WorkflowDefinitionConfiguration` /
  `WorkflowConfiguration` / `TaskConfiguration` + `ApprovalConfiguration`
  (CHECKs for the two-approver columns); `NexusDbContext` DbSets +
  fail-closed query filters for all three entities;
  `ApprovalExpiryService` loads the definition for the expiry outcome.
  **AiServiceUrl fix (Phase 6)**: `DependencyInjection` now reads the
  flat env var `NEXUS_AI_SERVICE_URL` first, then `Nexus:AiServiceUrl`,
  then the localhost default — the old code read only the section, so
  the Docker env var was ignored and `localhost:8000` inside the api
  container pointed at itself; `docker-compose.yml` api service now
  defaults to `http://ai-service:8000` (ai-service + frontend lines
  stay `localhost:8000`).
- **API**: `WorkflowsController` + `TasksController` under
  `Controllers/V1/` (routes per contracts §§8–9, 12);
  `ApiControllerBase` maps `unprocessable` → 422 (already existed).
  No controller for workflow instances (no contract endpoint).
- **Tests** (every test file starts with `using Xunit;`):
  `Nexus.Domain.Tests` (structure validation, versioning/status rules,
  task transitions, approval quorum math),
  `Nexus.Application.Tests` (workflow CRUD/versioning, execute
  idempotency, two-approver decide incl. one-approval-insufficient,
  checkpoint-retry incl. no-restart-when-already-running, tasks),
  `Nexus.Infrastructure.Tests` (tenant isolation for definitions /
  instances / tasks + soft-delete invisibility + fail-closed),
  `Nexus.Security.Tests` (401 unauthenticated, 403 cross-tenant,
  workflow create/get/execute 201/200/202 + replay, cycle 422, PUT
  version 2 + delete 409, task create/complete/assign-404).

## What is built (Phase 5 — Memory / RAG)

- **Domain**: `KnowledgeDocument` (Uploaded → Processing → Ready/Failed,
  Failed → Processing retry; versioning via `LogicalDocumentKey` +
  `PreviousVersionId`, a re-upload is a NEW row, never an overwrite),
  `KnowledgeChunk` (immutable once embedded; point id = row id),
  `Memory` (Conversation/Working/LongTerm/Episodic/Semantic/OrgKnowledge;
  retention: conversation 90 days after last access, episodic 1 year,
  long-term/semantic/org-knowledge while the org exists),
  `Conversation` + `ConversationMessage` (citations as JSON). File rules:
  PDF/DOCX/TXT/MD/CSV, 50 MB max (52,428,800 bytes). All five entities
  carry `OrganizationId` + global query filters. Migration
  `20261129_Phase5MemoryRag` (5 tables, hand-written — verify with
  `dotnet ef` on Mohamed's device).
- **Application**: MediatR commands/queries + FluentValidation + DTOs for
  knowledge documents (list/get/delete/versions/chunks), upload
  (multipart, 202, `file_too_large` 413 / `unsupported_media_type` 415,
  idempotency key `knowledge-upload:{key}`), ask (202 with executionId +
  conversationId; 422 `unprocessable` when no indexed documents, 404 for
  a foreign documentId, idempotency key `knowledge-ask:{key}`),
  conversations (list/get/delete; Member sees own only) and memory
  entries (list/delete). `IAgentConfigSnapshotBuilder` (extracted from
  the Phase 4 execution start — same snapshots, no behaviour change).
  `IKnowledgeFileStorage` + `IEventDedupStore` interfaces.
- **Infrastructure**: `LocalFileStorage` (bytes under
  `NEXUS_KNOWLEDGE_STORAGE_PATH`, default `data/knowledge` locally and
  `/app/data/knowledge` in Docker via the shared `knowledge-data`
  volume; layout `{orgId}/{documentId}/v{version}/{file}`; the DB stores
  a relative path, never a URL), `DocumentEventConsumer` (queue
  `nexus.api.document-events`, bindings `document.*` + `knowledge.asked`,
  **Redis-backed event dedup** — the Phase 4 open issue, implemented for
  document events) + `DocumentEventApplier` (completed → Ready + chunk
  rows + superseded-version Qdrant points deleted; failed → Failed +
  error code; idempotent, org-scoped), `RedisEventDedupStore` /
  `InMemoryEventDedupStore` (key `nexus:dedup:event:{eventId}`, TTL 24h),
  `AiServiceClient.DeleteVersionPointsAsync`. The execution-event
  consumer keeps its in-memory dedup (still open — see handover).
  `ExecutionEventApplier` now appends a completed knowledge answer
  (with citations) to its conversation as the assistant message.
- **API**: `KnowledgeController` + `MemoryController` under
  `Controllers/V1/` (routes per contracts §§10–11); `ApiControllerBase`
  maps `file_too_large` → 413, `unsupported_media_type` → 415,
  `service_unavailable` → 503. SignalR: `document.status_changed` on
  the NotificationHub (`org:{orgId}` group).
- **Tests** (every test file starts with `using Xunit;`):
  `Nexus.Domain.Tests` (file types, document state machine, memory
  retention/scope), `Nexus.Application.Tests` (upload validation +
  versioning + idempotency, ask 422/404/202, delete 409, conversation
  visibility), `Nexus.Infrastructure.Tests` (tenant isolation for
  documents/chunks/memories/conversations + document-event applier),
  `Nexus.Api.Tests` (error-code → HTTP-status mapping: 422/413/415/404/409).

## What is built (Phase 4 — Agent Engine)

- **Domain**: `Agent` (9 fixed types, `AgentTypes`), versioned immutable
  `AgentConfig` (exactly one active per agent; default
  `qwen2.5-coder:7b`, temperature 0.2, token budget 50000, timeout 300s,
  max retries 2), `Tool` (seed catalog: `web_search`, `email`,
  `database_readonly`), `ToolPermission` (per-agent grants, max calls per
  execution), `OrganizationToolSetting` (org-level tool switch),
  `Execution` + `ExecutionStep` (state machine: Pending → Running →
  Paused / WaitingApproval → Completed / Failed / Cancelled / TimedOut;
  Failed → Pending is the retry transition), `Approval` +
  `ApprovalHistory` (single approver, 24h expiry, expiry is a defined
  outcome — never auto-approve, never hang), `OutboxMessage` (reliable
  RabbitMQ publishing). All tenant entities carry `OrganizationId` +
  global query filters; `Tool` and `OutboxMessage` are unfiltered by
  design. Migration `20261129_Phase4AgentEngine` (10 tables, hand-written
  — verify with `dotnet ef` on Mohamed's device).
- **Application**: MediatR commands/queries + FluentValidation + DTOs for
  agents CRUD + configure (`agents.read/create/update/delete/configure`),
  agent execution history, tools list/configure (`tools.read/configure`),
  ad-hoc execution start (202, idempotency key `exec-start:{key}`,
  agent-config snapshots sent to the AI service), pause/resume/cancel
  (cancel accepts `workflows.cancel` **or** `executions.cancel`)/retry
  (Failed only; retry is **from start** in Phase 4 — checkpoint-resume
  retry is Phase 6), approvals list/get/decide/audit
  (`approvals.read/decide`; decide is Owner/Admin only, 410
  `approval_expired` when past expiry, 409 when already decided, second
  modification request fails the execution with `approval_rejected`).
  Org creation seeds the 9 agents + default configs + tool grants
  (`IAgentSeeder`, called from `CreateOrganizationCommandHandler`).
- **Infrastructure**: `AiServiceClient` (REST to the AI service:
  `POST /executions`, `GET /executions/{id}`, `POST .../cancel`,
  `POST .../resume-approval`), `OutboxPublisher` + `OutboxRelayService`
  (5s poll, durable `nexus.events`/`nexus.commands` exchanges),
  `ExecutionEventConsumer` (queues `nexus.api.execution-events` /
  `nexus.api.approval-events`, ack-after-handle, malformed → dead-letter,
  in-memory event-id dedup — Redis dedup is Phase 5),
  `ExecutionEventApplier` (idempotent upserts by `(ExecutionId, StepKey)`,
  terminal state wins), `ApprovalExpiryService` (15 min sweep, applies the
  shared `ApprovalExpiry.Expire()`).
- **API**: `AgentsController`, `ToolsController`, `ExecutionsController`,
  `ApprovalsController` under `Controllers/V1/`; SignalR hubs
  `ExecutionHub` (`/hubs/executions`), `ApprovalHub`
  (`/hubs/approvals`), `NotificationHub` (`/hubs/notifications`) with
  `org:{orgId}` / `execution:{id}` / `approvals:{orgId}` groups and the
  `RealtimeNotifier` broadcaster. Single-instance local deployment: **no
  Redis SignalR backplane in Phase 4** (deferred — see handover).
- **Tests** (every test file starts with `using Xunit;`):
  `Nexus.Domain.Tests` (agent types, execution transitions, approval
  expiry, tool catalog), `Nexus.Infrastructure.Tests` (tool/agent
  seeding, cross-org isolation, event applier incl. approval-requested),
  `Nexus.Application.Tests` (Phase 4 validators),
  `Nexus.Security.Tests` (9 seeded agents on org creation, tools list,
  Member 403s, execution start 202 + idempotency replay, cancel 409 on
  second cancel, approval decide approve → 409 on repeat, cross-tenant
  403). The Phase 2 (15) + Phase 3 tests are untouched and must still
  pass. Tests use the EF Core in-memory provider — no Docker/SQL Server
  needed. SQL Server integration is verified on Mohamed's device.

## What is built (Phase 3)

- Solution `Nexus.sln` with 4 source projects + 5 test projects.
- **Domain** (`Nexus.Domain`): `Organization`, `User`,
  `OrganizationMembership`, `Role`, `Permission`, `RolePermission`,
  `UserRole`, `RefreshToken`, `PasswordResetToken`, `AuditLog`, plus
  `AuditableEntity`. `PermissionCatalog`: the four fixed roles
  (Owner/Admin/Member/Viewer) and the full permission catalog
  (API contracts §3.3). Owner holds `*`; Admin holds everything except
  `organizations.delete`; Viewer is read-only and does **not** hold
  `users.read` (§5.8).
- **Infrastructure** (`Nexus.Infrastructure`): `NexusDbContext` with EF
  Core global query filters (`OrganizationId` + `IsDeleted`, fail-closed
  — no tenant matches nothing) for every tenant entity, one
  `IEntityTypeConfiguration` per entity, and the initial migration
  `20261129_InitialIdentity` (10 tables). `JwtTokenService` (HMAC-SHA256,
  15-minute access tokens), `RefreshTokenService` (SHA-256 hashed tokens,
  max 30 days, rotate-on-every-use, reuse revokes the whole family),
  `PasswordHasherService` (ASP.NET Core Identity hasher),
  `ICurrentTenant` from JWT claims, Redis rate-limit/idempotency stores
  with a clearly-labelled in-memory fallback, `AuditLogWriter`
  (append-only), and runtime permission seeding (deterministic GUIDs).
- **Application** (`Nexus.Application`): MediatR commands/queries +
  FluentValidation validators + DTOs + `Result<T>`/`PagedResult` for:
  org create/get/update/settings/delete, login, refresh, logout,
  logout-all, change-password, forgot/reset-password, GET `/auth/me`,
  org users list/invite/get/patch/delete, roles assign + roles list.
  Validation + logging pipeline behaviours. Password policy (Phase 3
  decision): minimum 8 characters, at least 1 letter + 1 digit.
- **API** (`Nexus.Api`): controllers under `Controllers/V1/`
  (`AuthController`, `OrganizationsController`, `UsersController`,
  `RolesController`). JWT bearer auth + one authorization policy per
  permission code, enforced server-side on every endpoint.
  `TenantMiddleware` enforces path `organizationId` == JWT
  `organizationId` (403 `forbidden` on mismatch, never 404).
  `RateLimitMiddleware` (login 5/min per IP; authenticated 120/min per
  user, 1000/min per org; 429 + `Retry-After`). Language resolution:
  `Accept-Language` → user preference → org default → `ar`.
  `Program.cs` wires DbContext + MediatR + auth, seeds the permission
  catalog at startup, keeps `/health` + `/ready` working.
- **Tests** (every test file starts with `using Xunit;`):
  `Nexus.Infrastructure.Tests` (tenant-isolation tests that fail if a
  query filter is removed, refresh-rotation tests, audit-log tests),
  `Nexus.Security.Tests` (API-level tests via `WebApplicationFactory`:
  cross-tenant 403s, Member/Viewer permission checks, refresh rotation,
  logout), `Nexus.Domain.Tests` (refresh-token invariants, permission
  catalog), `Nexus.Application.Tests` (validators). The Phase 2 tests
  (15) are untouched and still pass. Tests use the EF Core in-memory
  provider — no Docker/SQL Server needed. SQL Server integration is
  verified on Mohamed's device.

## How to build / run (on Mohamed's device)

```powershell
cd backend
dotnet restore
dotnet build Nexus.sln
dotnet test Nexus.sln
```

Apply the migration and run the API (from `backend/`):

```powershell
dotnet ef database update --project src\Nexus.Api
dotnet run --project src\Nexus.Api
# in another terminal:
curl.exe -i http://localhost:5000/health
curl.exe -i http://localhost:5000/ready
```

Register the first organization (creates the org + first Owner) and
log in:

```powershell
curl.exe -s -X POST http://localhost:5000/api/v1/organizations `
  -H "Content-Type: application/json" `
  -d '{"name":"Acme","defaultLanguage":"ar","owner":{"email":"owner@acme.example","fullName":"Owner","password":"Owner1234","language":"ar"}}}'
curl.exe -s -X POST http://localhost:5000/api/v1/auth/login `
  -H "Content-Type: application/json" `
  -d '{"email":"owner@acme.example","password":"Owner1234"}'
```

Full verification commands (including the cross-tenant 403 check and
refresh rotation) are in `docs/handover/phase3.md`.

Expected: `/health` returns 200 with `status: "healthy"`. `/ready`
returns 200 (`healthy`/`degraded`) or 503 (`unhealthy`) depending on
whether the local dependencies (SQL Server, Redis, RabbitMQ, Qdrant,
Ollama, AI service) are actually running — with no dependencies
running, expect 503 with every check `unhealthy`, which is the correct
behaviour, not a bug.

Expected container entrypoint (used by the infra worker's Dockerfile):
`dotnet Nexus.Api.dll` (the API listens on `http://+:5000` via
`ASPNETCORE_URLS=http://+:5000` when that variable is set).

## Configuration (environment variables — canonical names)

`NEXUS_ENVIRONMENT`, `NEXUS_API_URL`, `NEXUS_AI_SERVICE_URL`
(default `http://localhost:8000`), `NEXUS_OLLAMA_URL`,
`NEXUS_QDRANT_URL`, `NEXUS_REDIS_CONNECTION` (default `localhost:6379`),
`NEXUS_RABBITMQ_HOST`, `NEXUS_SQLSERVER_CONNECTION` (local non-Docker form),
`ConnectionStrings__NexusDb` (ASP.NET convention, set by Docker Compose),
`NEXUS_JWT_SECRET` (Phase 3: JWT signing secret, at least 32 characters,
**env-only, never in `appsettings.json`**; in Development the API
generates an ephemeral key and logs a loud warning if it is unset —
tokens will NOT survive a restart; in non-Development a missing secret
fails startup). `NEXUS_KNOWLEDGE_STORAGE_PATH` (Phase 5: where uploaded
knowledge bytes live; default `data/knowledge` locally,
`/app/data/knowledge` in Docker — the shared `knowledge-data` volume,
mounted at the same path in the api and ai-service containers).
No other secrets in code — `appsettings.json` contains
non-secret defaults only (`Nexus:Jwt` issuer/audience/minutes,
`Nexus:RateLimits`).

## What is NOT built yet

Workflows (Phase 6) ARE built — see above. Still missing: no frontend
screens, no billing logic, no SignalR Redis backplane (single-instance
local), no social/external IdPs, no forgot-password email delivery (the
endpoint returns the documented 202 shape; no email provider is chosen
yet — README open question 7), no invitation accept endpoint (Phase 7),
no workflow scheduler (`schedule_cron` is a stored field only),
no frontend workflow builder (definitions are API/contract-level).
Those are Phases 7–8.

## ⚠️ NOT verified in this VM

This VM has **no .NET SDK and no Docker**, so `dotnet build`, `dotnet test`,
`dotnet run` and `dotnet ef` were **never run here and must not be claimed
to have passed**. All NuGet package versions in the `.csproj` files that
were added in Phase 3 are believed to exist for .NET 10 but are
**unverified** — run `dotnet restore` / `dotnet build` on Mohamed's
device and pin to the versions that actually restore. **Phase 4 adds
`RabbitMQ.Client 7.1.2` (also UNVERIFIED — 7.x async API)**. The initial
migration + model snapshot are **hand-written** (no SDK here) and must be
verified with `dotnet ef database update` followed by an empty
`dotnet ef migrations add` reporting no model changes — this applies to
the Phase 4 migration `20261129_Phase4AgentEngine` as well. What WAS checked
here: every `.csproj` parses as well-formed XML, every `.cs` file has
balanced braces/parens/brackets, no secret values appear in any file
(only environment-variable names), and the file tree matches
folder-structure §5 Phase 4 rows. See the Phase 4 handover report
(`docs/handover/phase4.md`) for the exact check results.
