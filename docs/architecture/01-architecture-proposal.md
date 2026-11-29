# NEXUS AI — Architecture Proposal (Phase 1)

> **Status:** Proposal for approval. Docs only — nothing here is built, running, or tested.
>
> **Parent document:** [`../README.md`](../README.md) — the locked decisions in that README are the source of truth. This document explains and applies them; it does not change them.

## ملخص عربي

هذا المستند يقترح معمارية NEXUS AI كاملة: واجهة خلفية .NET (API) تتولى الهوية والمنظمات والموافقات والبيانات، وخدمة ذكاء اصطناعي Python (FastAPI + LangGraph) تتولى الوكلاء التسعة، وقاعدة بيانات SQL Server مشتركة مع عزل كامل بين المنظمات عبر `OrganizationId` وفلاتر EF Core، و Qdrant للبحث الدلالي، و Redis و RabbitMQ و SignalR للتواصل اللحظي والمهام غير المتزامنة. كل شيء يعمل محليًا على Docker، والنماذج محلية عبر Ollama. لا يوجد كود بعد — هذه خطة تحتاج موافقة محمد قبل التنفيذ.

---

## 1. Vision

**NEXUS AI is an Autonomous Multi-Agent Business Operating System, sold as multi-tenant SaaS to other companies.**

A customer company signs up as an **Organization**. Its people log in, upload company knowledge (documents in Arabic and/or English), and ask the system to do work — starting with answering questions from that knowledge with citations and producing reports. Behind one request, nine specialised agents collaborate in a single coordinated, stateful LangGraph: a Supervisor owns the execution, Planning breaks it down, Research retrieves evidence, Reviewer checks it, Documentation writes the deliverable. A human approver (the Organization Admin/Owner by default) gates anything that leaves the system or changes state, and every step is recorded.

**What it is not:**

- Not a chatbot product. The agents are not independent chatbots users talk to one by one; they are roles inside one orchestration.
- Not a hosted-LLM wrapper. The LLM runs locally on Ollama. There is no external AI API key and no per-token bill.
- Not a single-tenant tool. Multi-tenancy is a first-class design constraint from day one, not a later migration.
- Not a production deployment yet. Phase 1–7 run on Mohamed's own device in local Docker on localhost. Production hosting is a Phase 8 decision.

**Quality over speed.** Each phase is verified before the next starts. Phase 1 ends with Mohamed's approval, not with code.

---

## 2. Design Principles

| # | Principle | What it means in practice |
|---|---|---|
| 1 | **Tenant isolation is structural, not conventional** | `OrganizationId` on every tenant row, EF Core global query filters, Qdrant payload filter on every vector query, and tests that prove a tenant cannot see another tenant's data. A missing filter is a bug, not a style issue. |
| 2 | **The .NET API is the system of record; the AI service is the brain** | All durable state (users, organizations, executions, approvals, audit, knowledge metadata) lives in SQL Server and is owned by the .NET API. The Python service holds no authoritative business state; it holds orchestration state (LangGraph checkpoints) and talks to Qdrant for retrieval. |
| 3 | **No LLM output is trusted by default** | LLM output is validated (Pydantic schemas, allow-lists, output validators) before it drives a tool, a state change, or a user-facing answer. Tool outputs, web pages, and uploaded documents are treated as untrusted input. |
| 4 | **Humans gate consequences** | Anything that sends, publishes, deletes, spends, or changes external state requires a human approval that cannot be bypassed. Approvals expire after 24 hours. |
| 5 | **Every execution is observable** | Execution ID, User ID, Organization ID, Workflow ID, status, current agent, steps, timestamps, token usage, cost estimate, and error details are recorded for every run — in SQL Server, not only in logs. |
| 6 | **Async by default for long work** | Anything that can take more than a few seconds (agent execution, document ingestion, report generation) is asynchronous: the API accepts, queues, and returns; SignalR pushes progress; the client polls only as a fallback. |
| 7 | **Swap by config, not by rewrite** | The LLM provider and the per-agent model are configuration. Swapping `qwen2.5-coder:7b` for another generation model, or adding a general model for Supervisor/Planning/Research, must not require changing agent logic. |
| 8 | **Idempotent retries, versioned contracts** | Retried operations are safe to repeat (idempotency keys where a repeat would duplicate an effect). Public API contracts are versioned (`/api/v1/...`); breaking changes get a new version. |
| 9 | **Tests mock the LLM** | No test depends on a live Ollama model. AI behaviour is evaluated with recorded / stubbed provider responses and dedicated eval suites. |

---

## 3. Bounded Contexts / Modules

The system is organised into bounded contexts. In the .NET backend these map to Clean Architecture modules (one Application/Domain slice per context, sharing one SQL Server database with a shared schema). In the AI service they map to LangGraph subgraphs / node groups and tool groups. The frontend maps them to lazy-loaded feature areas.

| Bounded context | Owns | Key entities / aggregates | Notes |
|---|---|---|---|
| **Identity** | Users, authentication, sessions, refresh tokens | `User`, `RefreshToken`, `UserSession` | JWT + refresh-token rotation. Passwords hashed; never logged. |
| **Organizations** | Tenants, membership, settings (language, defaults) | `Organization`, `OrganizationMember`, `OrganizationSettings` | One Organization = one tenant. Language setting lives here (per-org, per-user override on `User`). |
| **Authorization** | Roles, permissions, policies | `Role`, `Permission`, `RolePermission`, `UserRole` | RBAC + permission-based auth. Permissions are checked server-side on every endpoint and every tool call. |
| **Agents** | Agent definitions and configuration | `AgentDefinition`, `AgentConfiguration`, `AgentToolPermission` | Identity, system instructions, LLM (model, parameters), tool permissions, memory config, limits, token budget, timeout, retry policy. The 9 agents are rows here, configured — not hard-coded in Python. |
| **Workflows** | Workflow definitions (graphs of steps, human gates) | `WorkflowDefinition`, `WorkflowStep`, `WorkflowVersion` | Versioned. A running execution pins the workflow version it started with. |
| **Tasks / Executions** | Runs of workflows / agent work, steps, usage | `Execution`, `ExecutionStep`, `ExecutionEvent`, `TokenUsage` | Every execution: Execution ID, User ID, Org ID, Workflow ID, status, current agent, steps, timestamps, token usage, cost estimate, error details. |
| **Knowledge** | Uploaded documents, chunks, versions, citations | `KnowledgeDocument`, `KnowledgeDocumentVersion`, `KnowledgeChunk` (metadata in SQL Server; vectors in Qdrant) | PDF/DOCX/TXT/Markdown/CSV, 50 MB max/file initially. Chunking ~1,000 tokens / ~200 overlap. Citations reference `KnowledgeDocumentVersion` + chunk. |
| **Approvals** | Human-in-the-loop gates | `ApprovalRequest`, `ApprovalDecision`, `ApprovalAudit` | Single approver = Org Admin/Owner by default; 24 h expiry; approve / reject / request-modification; full audit; never bypassable. |
| **Monitoring** | Health, metrics, audit, logs | `AuditLog`, `SystemMetric` (plus OpenTelemetry traces/metrics/logs, Serilog structured logs) | Audit logs are append-only business records in SQL Server; telemetry is operational. |
| **Billing** | Plans, subscriptions, usage records, invoices (schema scaffolding only in early phases; no billing logic) | `Subscription`, `Plan`, `UsageRecord`, `Invoice` | Context exists in the architecture so metering hooks are placed from the start. **No pricing, no payment provider, and no billing logic are decided in Phase 1.** Usage records (tokens, time) are collected from Phase 4 onwards because executions already track them — that is execution observability, not billing. Pricing, quota enforcement, and invoice generation are deferred to Phase 8 / the commercial decision. |
| **Memory** | Conversation / working / long-term / episodic / semantic memory | `Conversation`, `ConversationMessage`, `MemoryEntry`, `MemoryRetentionPolicy` | SQL Server holds metadata + conversation history; Qdrant holds semantic vectors. Retrieval is always scoped by `OrganizationId` (and `UserId` where the memory is personal). |
| **Tools** | Tool registry, tool calls, tool results | `ToolDefinition`, `ToolCall`, `ToolCallResult` | First tools: Web Search, Email, Database (read-only). Tool calls are validated against the calling agent's `AgentToolPermission` before execution. |

### Module dependency direction (Clean Architecture, .NET)

```
Presentation (API controllers, SignalR hubs)
  → Application (MediatR handlers, CQRS, FluentValidation, DTOs)
    → Domain (entities, aggregates, domain events, policies — no infrastructure)
Infrastructure (EF Core, SQL Server, Redis, RabbitMQ, SignalR backing, Serilog, OpenTelemetry)
  implements interfaces defined in Application/Domain
```

Rules: Domain depends on nothing. Application depends only on Domain. Infrastructure depends on Application/Domain (to implement its interfaces). Presentation depends on Application. **Architecture tests enforce this direction** — a test fails if, for example, Domain references EF Core or Application references a concrete infrastructure class.

### AI service module layout (conceptual — full tree in `02-folder-structure.md`)

FastAPI app → LangGraph orchestration (`graph/`) → agent nodes (`agents/`, one module per agent) → LLM provider abstraction (`llm/`) → tools (`tools/`, one module per tool, permission-checked) → RAG / memory (`rag/`, `memory/`) → evaluation (`evals/`). The AI service never writes business state directly to SQL Server; it calls the .NET API (or receives a scoped job payload) for anything durable outside Qdrant and its own checkpoints.

---

## 4. C4-Style Architecture

### 4.1 Level 1 — System Context

```mermaid
flowchart TB
    User["👤 User\n(employee of a customer company)\nArabic or English"]
    Admin["👤 Organization Admin / Owner\n(approver by default)"]
    Nexus["NEXUS AI\nAutonomous Multi-Agent\nBusiness Operating System\n(multi-tenant SaaS)"]
    Ollama["Ollama (local)\nLLM runtime\nnomic-embed-text / qwen2.5-coder:7b"]
    WebSearch["Web Search provider\n(first tool — provider TBD Phase 4)"]
    EmailSvc["Email provider\n(first tool — provider TBD Phase 4)"]

    User -->|"uses (browser)"| Nexus
    Admin -->|"approves / rejects"| Nexus
    Nexus -->|"embeddings + generation\n(localhost:11434)"| Ollama
    Nexus -->|"search queries"| WebSearch
    Nexus -->|"send / read email"| EmailSvc
```

**In scope:** everything inside the NEXUS AI box — web app, API, AI service, databases, queues, vector store — all running in local Docker on Mohamed's device for Phases 1–7.

**Out of scope in Phase 1:** production hosting, a public domain, payment processing, and any internal business API of a customer (none exist yet). The Email and Web Search providers are external dependencies whose **providers are not yet chosen** (Phase 4); the architecture only fixes that they sit behind a tool interface with permission checks.

### 4.2 Level 2 — Containers

```mermaid
flowchart TB
    subgraph Client["User device"]
        Browser["Angular SPA\n(latest stable, standalone,\nSignals, Angular Material)\nlocalhost:4200"]
    end

    subgraph Docker["Local Docker — Mohamed's device (localhost)"]
        API[".NET API\nASP.NET Core (.NET 10)\nClean Architecture, CQRS/MediatR\nJWT + RBAC/permissions\nlocalhost:5000"]
        AI["AI Service\nPython + FastAPI + LangGraph\n9 agents, RAG, tools\nlocalhost:8000"]
        SQL["SQL Server\nsystem of record\nlocalhost:1433"]
        Redis["Redis\ncache, SignalR backplane,\nrate-limit counters, idempotency\nlocalhost:6379"]
        MQ["RabbitMQ\nasync jobs + events\nlocalhost:5672 / 15672"]
        Qdrant["Qdrant\nvector DB\norg-filtered retrieval\nlocalhost:6333 / 6334"]
        Ollama["Ollama\nnomic-embed-text:latest\nqwen2.5-coder:7b\nlocalhost:11434"]
    end

    Browser -->|"HTTPS/HTTP JSON\n/api/v1/*, SignalR"| API
    API -->|"EF Core"| SQL
    API -->|"cache / pub-sub"| Redis
    API -->|"publish jobs/events"| MQ
    API -->|"REST: start execution,\nfetch status, cancel"| AI
    AI -->|"job results / events\n(callback to API)"| API
    AI -->|"consume jobs"| MQ
    AI -->|"vectors: upsert/query\n(org filter mandatory)"| Qdrant
    AI -->|"embed + generate"| Ollama
    API -->|"SignalR (via Redis backplane)"| Browser
```

| Container | Technology | Responsibility | State it owns |
|---|---|---|---|
| Angular SPA | Angular latest stable, TypeScript | All user interaction; uploads, questions, approvals, execution tracking, reports | None durable (tokens in memory / secure storage per Phase 3 decision; no business data cached beyond the session) |
| .NET API | ASP.NET Core .NET 10 | Auth, tenancy, validation, orchestration of record, approvals, audit, file metadata, job publishing | SQL Server (via EF Core), Redis, RabbitMQ |
| AI Service | Python, FastAPI, LangGraph | Agent graph execution, RAG, tool calling, memory retrieval, evaluation hooks | LangGraph checkpoints, Qdrant vectors (retrieval data, not business record) |
| SQL Server | SQL Server | System of record: everything listed in §3 | All durable business data |
| Redis | Redis | Cache, SignalR backplane, rate-limit counters, idempotency keys, short-lived job state | Ephemeral — loss is recoverable |
| RabbitMQ | RabbitMQ | Async job queue (ingestion, execution, email) and domain events | Durable queues for jobs that must not be lost |
| Qdrant | Qdrant | Vector storage + semantic search for knowledge and memory | Vectors + payloads (always carrying `organization_id`); metadata mirrored in SQL Server |
| Ollama | Ollama | Local LLM runtime | Models (`nomic-embed-text:latest`, `qwen2.5-coder:7b`); no business data |

**Why two backends (.NET + Python)?** .NET owns identity, tenancy, transactions, and the durable record — the parts where strong typing, EF Core query filters, and transactional integrity matter most. Python owns the agent graph, because LangGraph, the LLM ecosystem, and embedding/RAG libraries are Python-native. The boundary is explicit (REST + RabbitMQ, §5) so neither side reaches into the other's database.

### 4.3 Level 3 — Component view (the two backends)

#### .NET API — key components

| Component | Responsibility |
|---|---|
| API controllers (`/api/v1/...`) | Thin HTTP layer: auth, model binding, returns DTOs. No business logic. |
| SignalR hubs | Push execution progress, approval requests, and completion to the browser. Scale-out via the Redis backplane. |
| MediatR handlers (Application) | One handler per command/query. CQRS: commands mutate, queries read. FluentValidation runs before every handler. |
| Domain services / aggregates | Invariants: e.g. an `ApprovalRequest` cannot transition from `Expired` to `Approved`; an `Execution` cannot move to a step its workflow does not allow. |
| EF Core `DbContext` + query filters | Global `HasQueryFilter(e => e.OrganizationId == _currentOrganizationId)` on every tenant entity. The current organization comes from the authenticated JWT claims, never from a request body field. |
| Outbox / event publisher | Domain events are published to RabbitMQ reliably (outbox pattern — decided here, implemented in Phase 2/3 — so an event is never lost if the broker is briefly down). |
| Background workers | Consume RabbitMQ jobs the API itself queued (e.g. post-approval follow-ups) — kept small; heavy agent work lives in the AI service. |
| Auth middleware | Validates JWT, loads refresh-token rotation state, enforces RBAC + permission policies (`RequirePermission("knowledge.ask")`, etc.). |

#### AI Service — key components

| Component | Responsibility |
|---|---|
| FastAPI routes | `POST /executions`, `GET /executions/{id}`, `POST /executions/{id}/cancel`, health/readiness. Thin; they start or inspect a graph run. |
| LangGraph graph | The single stateful graph. Nodes = agent steps (Supervisor, Planning, Research, Reviewer, Documentation, …); edges = sequential / parallel / conditional routing; interrupts = human-approval gates and pause/resume; checkpoints persist graph state so a run can resume. |
| Agent nodes (9) | One module per agent. Each node receives typed state, calls its configured LLM through the provider abstraction, optionally calls tools, and returns structured (Pydantic-validated) output. |
| LLM provider abstraction | `ILLMProvider` interface (conceptual): `embed()`, `generate()`, with Ollama as the only implementation in early phases. Model selection is per-agent configuration, read at run start. Token counts and timings are recorded per call. |
| Tool registry + executor | Tools are registered with a schema, a permission name, and an executor. Before any tool runs, the executor checks the calling agent's `AgentToolPermission` and the tool's own guards (e.g. Database tool: read-only connection, allow-listed query shapes, row/time limits; never raw LLM SQL against production). |
| RAG pipeline | Chunk → embed (`nomic-embed-text:latest`) → upsert to Qdrant with `organization_id` payload → retrieve with mandatory org filter + relevance scoring → re-rank / cite. Chunking: ~1,000 tokens, ~200 overlap. |
| Memory store | Conversation (recent turns), working memory (current execution scratchpad), long-term / episodic / semantic memory with retention/expiry rules. Retrieval is tenant-scoped. |
| Evaluation hooks | Every execution emits structured traces (which agent ran, which tool was chosen, what was retrieved, what was validated) so the Phase 4+ eval suites can score hallucination, tool selection, routing, retrieval, and recovery — without calling a live model in tests. |

---

## 5. .NET ↔ Python Communication

There are exactly **two** channels between the backends. No other coupling is allowed (in particular: the AI service never connects to SQL Server, and the .NET API never connects to Qdrant or Ollama).

### Channel A — Synchronous REST (control plane)

.NET API → AI service, HTTP/JSON, localhost:8000.

| Call | Purpose |
|---|---|
| `POST /executions` | Start a graph run. Body: Execution ID (generated by .NET), Org ID, User ID, Workflow ID + version, input, language, agent configuration snapshot, idempotency key. |
| `GET /executions/{id}` | Status / current agent / step summary (used for reconciliation and for clients that missed SignalR). |
| `POST /executions/{id}/cancel` | Request cancellation; the graph checks the flag at the next node boundary. |
| `GET /health`, `GET /ready` | Liveness / readiness for Docker healthchecks. |

Rules: every call carries an internal service credential (Phase 2/3 mechanism — not a user JWT forwarded blindly), a timeout, and a correlation ID (`X-Correlation-Id`) that flows into Serilog/OpenTelemetry on both sides. The .NET API treats AI-service slowness as a normal failure: timeout → mark execution `Failed`/`TimedOut` with error details, notify the user via SignalR, never hang a request thread.

### Channel B — Asynchronous RabbitMQ (work plane)

| Flow | Queue / exchange (names are proposed; final names fixed in Phase 2) | Purpose |
|---|---|---|
| .NET → AI | `nexus.executions.start` | Start execution (preferred path for long work — the API returns `202 Accepted` immediately). |
| .NET → AI | `nexus.knowledge.ingest` | Ingest an uploaded document: chunk, embed, upsert to Qdrant. |
| AI → .NET | `nexus.executions.events` | Step completed, agent changed, tokens used, approval needed, execution finished/failed. The .NET API persists these into `ExecutionStep` / `ExecutionEvent` and pushes them to SignalR. |
| AI → .NET | `nexus.executions.approval-result` | (Via the API, not directly) — approval decisions always flow through the .NET API, which resumes the graph. The AI service never accepts an approval from any other caller. |
| Either → dead-letter | `nexus.*.dlq` | Poison messages go to a dead-letter queue with the original payload and error, for inspection — never silently dropped. |

**Why both channels?** REST is for control (start / status / cancel — request/response, immediate). RabbitMQ is for work (jobs that take minutes, retries, and events that must survive a restart of either service). A synchronous HTTP call never carries a job that can run for minutes.

### Sequence sketch (detail in `03-component-communication.md`)

```
Browser → API: POST /api/v1/executions (ask a question)
API → RabbitMQ: nexus.executions.start
API → Browser: 202 Accepted { executionId }
RabbitMQ → AI: consume start
AI → (LangGraph runs: Supervisor → Planning → Research/RAG → Reviewer → Documentation)
AI → RabbitMQ: nexus.executions.events (progress per step)
RabbitMQ → API: persist step → SignalR → Browser (live progress)
AI → RabbitMQ: approval needed → API → SignalR → Admin approves (API) → API resumes graph
AI → RabbitMQ: execution finished → API persists report → SignalR → Browser shows report + citations
```

---

## 6. SignalR / RabbitMQ / Redis — Roles (No Overlap)

| Need | Technology | Why this one |
|---|---|---|
| Live progress to the browser (execution steps, approval prompts, completion) | **SignalR** (API → browser), Redis backplane for scale-out | Push, not polling; one persistent connection per client; backplane lets any API instance reach any client later. |
| Durable async work + events between services | **RabbitMQ** | Survives restarts; retries with backoff; dead-letter queue; decouples the API from AI-service speed. |
| Cache, rate-limit counters, idempotency keys, SignalR backplane | **Redis** | Fast, ephemeral, key-expiry native (approval-adjacent TTLs, rate-limit windows, idempotency key TTL). **Redis is never the system of record.** If Redis is flushed, the system re-derives state from SQL Server / re-queues from RabbitMQ. |
| Durable business state | **SQL Server** | Transactions, query filters, audit. |

**What does not happen:** the browser never talks to RabbitMQ or Qdrant; the AI service never writes to SQL Server; the frontend never calls Ollama. Every cross-boundary call goes through the owning service.

---

## 7. Multi-Tenancy Model

**Model: shared database, shared schema.**

One SQL Server database, one set of tables. Every tenant-owned row carries `OrganizationId` (GUID, non-nullable, indexed). There is no per-tenant database and no per-tenant schema — that is a deliberate Phase 1 decision: it keeps local Docker simple, keeps cross-tenant reporting/administration possible, and makes tenant provisioning a row insert rather than a migration.

### Enforcement (defence in depth — all four layers are required)

1. **Data — `OrganizationId` on every tenant row.** Tables without a tenant (e.g. global `Permission` catalogue) are explicitly marked as shared; everything else is tenant-scoped. A table added without `OrganizationId` must justify itself in review.
2. **ORM — EF Core global query filters.** `HasQueryFilter` on every tenant entity, bound to the current organization resolved from the authenticated user's claims. Developers do not add `Where(o => o.OrganizationId == ...)` by hand in queries — the filter does it, so a forgotten `Where` cannot leak data. Admin/maintenance paths that genuinely need cross-tenant access use an explicitly named, audited bypass (`IgnoreQueryFilters()` only inside a reviewed, logged scope).
3. **Vector — mandatory Qdrant payload filter.** Every Qdrant query includes `organization_id == <current org>` as a required filter. The RAG layer rejects any retrieval request that arrives without an organization ID. Chunk payloads always carry `organization_id`, `document_id`, and `document_version`.
4. **Tests — isolation tests are mandatory.** Phase 3 delivers tests that: create two organizations with similar data, authenticate as a user of Org A, and assert that no query, API response, RAG retrieval, or SignalR push returns Org B's data. These tests run in CI-equivalent local runs from Phase 3 onwards.

### Tenant context flow

```
JWT (user) → claims: user_id, organization_id, roles, permissions
  → .NET middleware resolves ICurrentTenant (organization_id)
    → EF Core query filters apply it automatically
    → RabbitMQ job payloads carry organization_id
      → AI service includes it in every Qdrant filter + every callback to the API
        → SignalR groups are per (organization_id, user_id); a client only joins its own groups
```

### What isolation does NOT mean

- It does not mean separate infrastructure per tenant locally — all tenants share the same local Docker services in Phases 1–7.
- It does not mean the AI service can be trusted to filter by itself — the API validates the organization on every callback, and Qdrant filters are applied in the retrieval layer, not left to the LLM.
- It does not mean secrets are per-tenant in Phase 1 — secret management (per-tenant credentials for Email/Web Search providers, encryption keys) is designed in Phase 2/3; the principle is fixed now (secrets never in code, prompts, or logs; sensitive data encrypted).

---

## 8. Data Overview (Key Tables — SQL Server)

This is a logical overview, not a migration. Exact columns, indexes, and constraints are defined in Phase 3 (Identity/Multi-Tenancy) and Phase 5 (Memory/RAG).

| Table | Tenant-scoped | Purpose |
|---|---|---|
| `Organizations` | — (is the tenant) | Tenant record, settings (default language, defaults) |
| `Users` | Yes (`OrganizationId`) | People; per-user language override |
| `OrganizationMembers` | Yes | Membership + status (invited / active / suspended) |
| `Roles`, `Permissions`, `RolePermissions`, `UserRoles` | `Roles` per-org; `Permissions` shared catalogue | RBAC + permission-based auth |
| `RefreshTokens`, `UserSessions` | Yes (via `UserId`) | JWT refresh-token rotation, session revocation |
| `AgentDefinitions`, `AgentConfigurations`, `AgentToolPermissions` | Yes | The 9 agents, configured per org (with system-wide defaults) |
| `WorkflowDefinitions`, `WorkflowSteps`, `WorkflowVersions` | Yes | Versioned workflow definitions |
| `Executions`, `ExecutionSteps`, `ExecutionEvents`, `TokenUsages` | Yes | Full execution record (see §2, principle 5) |
| `KnowledgeDocuments`, `KnowledgeDocumentVersions`, `KnowledgeChunks` | Yes | Upload metadata, versions; chunk metadata (vectors in Qdrant, keyed by chunk ID) |
| `Conversations`, `ConversationMessages`, `MemoryEntries` | Yes | Conversation + memory metadata |
| `ApprovalRequests`, `ApprovalDecisions` | Yes | Human-in-the-loop record; append-only decisions |
| `ToolDefinitions`, `ToolCalls`, `ToolCallResults` | Yes (calls/results) | Tool registry + audited call history |
| `AuditLogs` | Yes | Append-only business audit |
| `Subscriptions`, `Plans`, `UsageRecords`, `Invoices` | Yes | Billing scaffolding (schema only, no pricing / billing logic in Phase 1) |

**Qdrant collections (proposed, finalised in Phase 5):** one collection for knowledge chunks and one for semantic memory (or a single collection with a `kind` payload field — decided in Phase 5 when the embedding dimensionality is confirmed). Payload on every point: `organization_id` (mandatory), `document_id` / `memory_id`, `chunk_id`, `version`, `language`, `created_at`. No point is stored without `organization_id`.

---

## 9. Security Summary

(Detail and implementation live in Phases 2–3 and 8; this section fixes the principles so later phases cannot quietly drop them.)

- **Auth:** JWT (short-lived) + refresh-token rotation (reuse detection revokes the token family). RBAC + fine-grained permissions on every endpoint and every tool call.
- **Tenant isolation:** §7 — four layers, tested.
- **Secrets:** environment / Docker secrets only; never in code, never in prompts, never in logs. LLM prompts contain no credentials, no connection strings, no tokens.
- **Uploads:** type allow-list (PDF/DOCX/TXT/Markdown/CSV), 50 MB max per file, size enforced before processing, content-type validated by inspection not only by extension, storage outside the web root. Scanning mechanism chosen in Phase 2.
- **Prompt injection:** system instructions are not overridable by document or web content; retrieved text is labelled as data, never as instructions; tool arguments derived from LLM output are validated against schemas and allow-lists before execution.
- **Tool safety:** Database tool is read-only against production; the LLM never writes raw SQL that runs against production; Web Search and Email tools run through the registry with per-agent permission checks and per-call limits.
- **Output validation:** structured (Pydantic) agent outputs; a failed validation triggers a bounded retry with the error fed back, then a graceful failure — never a raw dump of invalid output to the user.
- **Resource limits:** per-execution token budget, timeout, and max iterations; per-tenant rate limits; per-file and per-request size limits. A runaway agent is stopped by the orchestrator, not by the user noticing.
- **Audit:** every approval decision, every tool call with side effects, every auth event, and every admin action is written to `AuditLogs`.
- **Encryption:** sensitive data encrypted at rest (field-level for secrets/credentials; TLS for transport even on localhost where the stack supports it without friction). Exact fields are listed in Phase 3.
- **Observability:** Serilog structured logs (no secrets, no PII beyond what the retention policy allows), OpenTelemetry traces with the Execution ID / correlation ID on every span.

---

## 10. Scaling Notes (Local-First, With a Path Out)

Phase 1–7 run on one machine. The architecture must still not paint itself into a corner for Phase 8.

| Concern | Now (local) | Later (production, Phase 8) — direction only, not a commitment |
|---|---|---|
| API scale | Single .NET API instance; SignalR backplane via Redis already in place | Add API instances behind a load balancer; backplane already exists, so this is configuration |
| AI scale | Single FastAPI instance; one Ollama | Scale the AI service horizontally for graph execution; Ollama becomes a GPU-backed pool or a dedicated inference host — the provider abstraction means the agents do not change |
| Queue scale | Single RabbitMQ | RabbitMQ clustering; queues already durable |
| Vector scale | Single Qdrant | Qdrant clustering / sharding by `organization_id` is compatible with the payload-filter design |
| DB scale | Single SQL Server | Read replicas for reporting/RAG metadata reads; tenant sharding is possible later but is **not** assumed — shared-schema is the model until a measured need changes it |
| Long executions | RabbitMQ + checkpoints; client follows via SignalR | Same pattern; add durable execution resume across AI-service restarts (LangGraph checkpoints already persist state) |
| Cost control | Track tokens + time per execution; budgets per agent | Budgets become enforceable quotas per organization (Billing context) |

**What is deliberately not designed now:** Kubernetes, multi-region deployment, and per-tenant infrastructure. Designing those before the product works locally would violate "quality over speed" by spending design effort on scale the product does not yet have.

---

## 11. Risks & Mitigations

| Risk | Mitigation in this architecture |
|---|---|
| `qwen2.5-coder:7b` is weak at Arabic planning / general reasoning | Provider abstraction + per-agent model config; Supervisor/Planning/Research are assigned a general model (candidate `qwen2.5:14b-instruct` / `qwen3:8b`, chosen by evaluation in Phase 4); the first use case is scoped so Research/Reviewer/Documentation do retrieval + summarisation, not open-ended planning |
| Local Ollama is slow on limited hardware | Async execution + progress via SignalR (the user is never blocked on a request); token/time budgets; model choice is a config change if hardware changes |
| Cross-tenant data leak | §7 — four layers, mandatory tests from Phase 3 |
| LLM hallucinates citations or invents sources | RAG returns cited chunks; Reviewer validates that every citation resolves to a real chunk in the org's knowledge; Documentation may only cite validated chunks |
| Prompt injection via uploaded docs / web pages | Retrieved content treated as untrusted data; tool args validated; no instruction-following from retrieved text; human approval gates consequences |
| Approval is bypassed under pressure ("just this once") | Approval is enforced in the .NET API + the graph interrupt; there is no code path that completes a gated step without an `ApprovalDecision` row. "Never bypass" is an architecture test, not a convention |
| Scope creep (mobile, billing, extra tools too early) | Phases are sequential; mobile is Phase 7, billing logic is Phase 8, tools beyond the first three need a Phase 4 decision |

---

## 12. Alternatives Considered (Briefly, So the Choice Is Auditable)

| Alternative | Why not chosen in Phase 1 |
|---|---|
| One backend only (all .NET, or all Python) | .NET is stronger for the durable, transactional, tenant-filtered record; Python is where LangGraph and the LLM/RAG ecosystem live. One language would force the weaker side to reimplement the other's strengths. |
| Database-per-tenant | Simpler isolation, but provisioning/migrations/backup complexity on a local machine, and no measured need. Shared-schema + filters + tests is the documented, testable middle ground. |
| Hosted LLM API (per-token billing) | Rejected by the locked decision: local Ollama, no API key, no monthly token cost. Cost is compute. |
| Agents as independent chatbots / microservices | Rejected: one coordinated stateful LangGraph. Independent chatbots cannot share execution state, checkpoints, or a single approval gate cleanly. |
| Synchronous agent execution over HTTP | Rejected for long work: a question that needs retrieval + review + a report takes longer than a request should live. Async (RabbitMQ + SignalR) is the default; sync REST is only for control. |

---

## 13. Approval Checklist for This Document

Mohamed — approving Phase 1 means agreeing to:

- [ ] The two-backend split (.NET API as system of record, Python AI service as the agent brain) and the two channels between them (REST for control, RabbitMQ for work).
- [ ] Shared database / shared schema multi-tenancy with `OrganizationId` + EF Core query filters + mandatory isolation tests.
- [ ] The 9 agents as configured roles inside one LangGraph, not independent chatbots.
- [ ] Local Ollama only (`nomic-embed-text:latest` embeddings, `qwen2.5-coder:7b` for code agents), with per-agent model swap by configuration and the general model chosen by evaluation in Phase 4.
- [ ] First tools only: Web Search, Email, Database (read-only); no arbitrary LLM code/SQL against production.
- [ ] Human approval: single approver (Org Admin/Owner), 24 h expiry, never bypassable.
- [ ] First use case: Company Knowledge Assistant (Supervisor → Planning → Research/RAG → Reviewer → Documentation).
- [ ] Local Docker on localhost with the ports in the README; production hosting deferred to Phase 8.
- [ ] The bounded contexts in §3, including Billing as scaffolding only (no pricing decided).
- [ ] The folder structure in `02-folder-structure.md` and the communication flow in `03-component-communication.md`.

If any box is not agreed, name it — the doc is updated and re-approved before Phase 2.
