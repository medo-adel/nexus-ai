# NEXUS AI — Folder Structure (Phase 1)

> **Status:** Proposal for approval. Docs only — this tree does not exist yet. No projects have been scaffolded, no files created.
>
> **Parent document:** [`../README.md`](../README.md) (locked decisions) · [`01-architecture-proposal.md`](01-architecture-proposal.md) (architecture this tree implements)

## ملخص عربي

هذا المستند يحدد شجرة المجلدات الكاملة للمشروع: `backend/` للـ .NET، و `ai-service/` للـ Python، و `frontend/` للـ Angular، و `mobile/` لاحقًا (Ionic)، و `infrastructure/docker/`، و `docs/`. كل تغيير عن المسودة الأولية موضّح سببه. لا يوجد كود بعد — هذه خطة تنظيم قبل بدء المرحلة 2.

---

## 1. How to Read This Document

- The tree below is the **target layout at the end of Phase 7**. Earlier phases create only the parts they need; a folder is not created until a phase needs it. Phase 2 creates `infrastructure/` and the solution/project skeletons; Phase 7 creates `mobile/`.
- **Changes from the initial sketch** are listed in §3, each with a stated reason. Nothing was changed silently.
- Folder names are lowercase with hyphens (`ai-service`, `infrastructure`) for top-level directories, matching Docker/CLI conventions; .NET project folders use PascalCase (`Nexus.Api`) because that is the .NET convention and the solution file references them by that name.
- This document defines **where things live**. It does not define file contents — those are defined by the phase that creates them.

---

## 2. Full Repository Tree

```
nexus-ai/                                  # repository root
│
├── README.md                               # repo readme: what NEXUS AI is, how to run locally (Phase 2+)
├── .gitignore                              # .NET / Python / Node / Docker ignores
├── .editorconfig                           # formatting: C#, Python, TypeScript
├── docker-compose.yml                      # local stack (Phase 2): api, ai-service, frontend,
│                                           #   sqlserver, redis, rabbitmq, qdrant, ollama
├── docker-compose.override.yml             # local-only overrides (ports, volumes) — not for production
│
├── backend/                                # ── .NET 10, ASP.NET Core Web API ──────────────
│   ├── Nexus.sln                           # solution: Api + Application + Domain + Infrastructure + Tests
│   │
│   ├── src/
│   │   ├── Nexus.Api/                      # Presentation: controllers, SignalR hubs, middleware, Program.cs
│   │   │   ├── Controllers/
│   │   │   │   └── V1/                     # versioned controllers: /api/v1/...
│   │   │   │       ├── AuthController.cs
│   │   │   │       ├── OrganizationsController.cs
│   │   │   │       ├── UsersController.cs
│   │   │   │       ├── AgentsController.cs
│   │   │   │       ├── WorkflowsController.cs
│   │   │   │       ├── ExecutionsController.cs
│   │   │   │       ├── KnowledgeController.cs
│   │   │   │       ├── ApprovalsController.cs
│   │   │   │       └── MonitoringController.cs
│   │   │   ├── Hubs/
│   │   │   │   └── ExecutionHub.cs         # SignalR: execution progress, approval prompts
│   │   │   ├── Middleware/
│   │   │   │   ├── TenantMiddleware.cs     # resolves ICurrentTenant from JWT claims
│   │   │   │   ├── ExceptionMiddleware.cs  # problem-details errors, correlation ID
│   │   │   │   └── RateLimitMiddleware.cs  # rate limiting (backed by Redis)
│   │   │   ├── Program.cs
│   │   │   └── appsettings.json            # non-secret defaults only; secrets via env / Docker secrets
│   │   │       appsettings.Development.json
│   │   │
│   │   ├── Nexus.Application/              # Application layer: CQRS, MediatR, DTOs, validation
│   │   │   ├── Common/
│   │   │   │   ├── Interfaces/             # ICurrentTenant, IUnitOfWork, IDateTime, IAiServiceClient, ...
│   │   │   │   ├── Behaviours/             # MediatR pipeline: validation, logging, performance
│   │   │   │   └── Models/                 # Result<T>, PagedResult<T>, ApiError
│   │   │   ├── Identity/                   # Auth: login, refresh-token rotation, sessions
│   │   │   │   ├── Commands/
│   │   │   │   └── Queries/
│   │   │   ├── Organizations/              # tenants, members, settings (incl. language)
│   │   │   ├── Authorization/              # roles, permissions, policies
│   │   │   ├── Agents/                     # agent definitions + configuration
│   │   │   ├── Workflows/                  # workflow definitions + versions
│   │   │   ├── Executions/                 # executions, steps, events, token usage
│   │   │   ├── Knowledge/                  # document upload metadata, versions, chunks
│   │   │   ├── Approvals/                  # approval requests + decisions
│   │   │   ├── Memory/                     # conversations, memory entries
│   │   │   ├── Tools/                      # tool registry + audited tool calls
│   │   │   ├── Monitoring/                 # audit queries, health, metrics
│   │   │   └── Billing/                    # plans, subscriptions, usage records (scaffolding only)
│   │   │       # One folder per bounded context (§3 of doc 01). Each holds its own
│   │   │       # Commands/Queries/DTOs/Validators — a context is never split across folders.
│   │   │
│   │   ├── Nexus.Domain/                   # Domain layer: entities, aggregates, domain events, policies
│   │   │   ├── Common/                     # BaseEntity, AuditableEntity, DomainEvent, ValueObjects
│   │   │   ├── Identity/                   # User, RefreshToken, UserSession
│   │   │   ├── Organizations/              # Organization, OrganizationMember, OrganizationSettings
│   │   │   ├── Authorization/              # Role, Permission, RolePermission, UserRole
│   │   │   ├── Agents/                     # AgentDefinition, AgentConfiguration, AgentToolPermission
│   │   │   ├── Workflows/                  # WorkflowDefinition, WorkflowStep, WorkflowVersion
│   │   │   ├── Executions/                 # Execution, ExecutionStep, ExecutionEvent, TokenUsage
│   │   │   ├── Knowledge/                  # KnowledgeDocument, KnowledgeDocumentVersion, KnowledgeChunk
│   │   │   ├── Approvals/                  # ApprovalRequest, ApprovalDecision
│   │   │   ├── Memory/                     # Conversation, ConversationMessage, MemoryEntry
│   │   │   ├── Tools/                      # ToolDefinition, ToolCall, ToolCallResult
│   │   │   ├── Monitoring/                 # AuditLog
│   │   │   └── Billing/                    # Subscription, Plan, UsageRecord
│   │   │       # Mirrors Nexus.Application's contexts one-to-one, so a developer can find
│   │   │       # the domain entity and its handler in the same relative place.
│   │   │
│   │   └── Nexus.Infrastructure/           # Infrastructure: implements Application interfaces
│   │       ├── Persistence/
│   │       │   ├── NexusDbContext.cs       # EF Core DbContext + global query filters (OrganizationId)
│   │       │   ├── Configurations/         # IEntityTypeConfiguration<T> per entity (one file per entity)
│   │       │   └── Migrations/             # EF Core migrations (Phase 3 onwards)
│   │       ├── Identity/                   # JwtTokenService, RefreshTokenService, PasswordHasher
│   │       ├── Messaging/
│   │       │   ├── RabbitMqPublisher.cs    # publishes to nexus.* queues/exchanges
│   │       │   ├── RabbitMqConsumer.cs     # consumes nexus.executions.events, etc.
│   │       │   └── Outbox/                 # outbox table + relay (reliable domain-event publishing)
│   │       ├── AiService/
│   │       │   └── AiServiceClient.cs      # REST client to the Python AI service (localhost:8000)
│   │       ├── Storage/                    # uploaded-file storage (local volume in Phases 2–7)
│   │       ├── Cache/                      # Redis cache + distributed rate-limit store
│   │       ├── SignalR/                    # Redis backplane wiring, group helpers (per org/user)
│   │       ├── Logging/                    # Serilog sinks + enrichers (correlation ID, tenant ID)
│   │       └── Telemetry/                  # OpenTelemetry tracing/metrics setup
│   │
│   └── tests/
│       ├── Nexus.Domain.Tests/             # unit: aggregates, invariants, domain events
│       ├── Nexus.Application.Tests/        # unit: handlers, validators (MediatR, mocked infra)
│       ├── Nexus.Infrastructure.Tests/     # integration: EF Core, query filters, migrations, Redis/RabbitMQ (testcontainers where applicable)
│       ├── Nexus.Api.Tests/                # API tests: controllers, auth, permissions, versioning
│       ├── Nexus.Architecture.Tests/       # architecture tests: layer dependency direction (Domain → nothing, etc.)
│       ├── Nexus.Security.Tests/           # security tests: tenant isolation (Org A cannot see Org B), auth bypass attempts
│       └── Nexus.E2E.Tests/                # end-to-end: full local stack flows (Phase 7–8)
│
├── ai-service/                             # ── Python, FastAPI, LangGraph ──────────────────
│   ├── README.md                           # ai-service readme: run, env vars, model config
│   ├── pyproject.toml                      # dependencies + tooling (ruff, pytest, mypy)
│   ├── .env.example                        # example env (Ollama URL, Qdrant URL, ports) — no real secrets
│   ├── Dockerfile                          # ai-service image (Phase 2)
│   │
│   ├── app/
│   │   ├── main.py                         # FastAPI app entrypoint
│   │   ├── config.py                       # settings (Pydantic Settings): Ollama, Qdrant, RabbitMQ, limits
│   │   ├── api/
│   │   │   ├── routes/
│   │   │   │   ├── executions.py           # POST /executions, GET /executions/{id}, POST .../cancel
│   │   │   │   ├── health.py               # GET /health, GET /ready
│   │   │   │   └── knowledge.py            # ingestion trigger/status (called via queue; status via API)
│   │   │   └── schemas.py                  # Pydantic request/response models (versioned)
│   │   ├── graph/
│   │   │   ├── state.py                    # LangGraph state schema (typed, Pydantic)
│   │   │   ├── builder.py                  # graph construction: nodes, edges, routing, interrupts
│   │   │   ├── checkpoints.py              # checkpoint persistence (pause/resume)
│   │   │   └── routing.py                  # conditional routing + delegation logic
│   │   ├── agents/
│   │   │   ├── base.py                     # shared agent node base (config, LLM call, structured output, limits)
│   │   │   ├── supervisor.py
│   │   │   ├── planning.py
│   │   │   ├── research.py
│   │   │   ├── developer.py
│   │   │   ├── database.py
│   │   │   ├── testing.py
│   │   │   ├── reviewer.py
│   │   │   ├── documentation.py
│   │   │   └── analyst.py
│   │   │       # One module per agent (9). Agent behaviour comes from AgentConfiguration
│   │   │       # (fetched from the .NET API at run start) — not hard-coded in these files.
│   │   ├── llm/
│   │   │   ├── provider.py                 # ILLMProvider interface: embed(), generate()
│   │   │   ├── ollama.py                   # Ollama implementation (localhost:11434)
│   │   │   ├── models.py                   # per-agent model config, token counting, budgets
│   │   │   └── prompts.py                  # system-prompt templates (per agent, per language ar/en)
│   │   ├── tools/
│   │   │   ├── registry.py                 # tool registry: schema, permission name, executor
│   │   │   ├── executor.py                 # permission check + guards + call recording
│   │   │   ├── web_search.py               # Web Search tool (provider TBD Phase 4)
│   │   │   ├── email.py                    # Email tool (provider TBD Phase 4)
│   │   │   └── database.py                 # Database tool — READ-ONLY; allow-listed shapes, limits
│   │   ├── rag/
│   │   │   ├── chunking.py                 # ~1,000 tokens / ~200 overlap
│   │   │   ├── embeddings.py               # nomic-embed-text:latest via Ollama
│   │   │   ├── vector_store.py             # Qdrant client; mandatory organization_id filter
│   │   │   ├── retrieval.py                # retrieval + relevance scoring + re-ranking
│   │   │   └── citations.py                # citation building + validation (chunk must exist in-org)
│   │   ├── memory/
│   │   │   ├── conversation.py             # conversation memory (recent turns)
│   │   │   ├── working.py                  # short-term working memory (execution scratchpad)
│   │   │   ├── long_term.py                # long-term / episodic / semantic memory
│   │   │   └── retention.py                # expiration / retention rules
│   │   ├── messaging/
│   │   │   ├── publisher.py                # publishes nexus.executions.events to RabbitMQ
│   │   │   └── consumer.py                 # consumes nexus.executions.start, nexus.knowledge.ingest
│   │   ├── evaluation/
│   │   │   ├── traces.py                   # structured execution traces for evals
│   │   │   └── scorers.py                  # hallucination / tool-selection / routing / retrieval scorers
│   │   └── security/
│   │       ├── injection.py                # prompt-injection guards (retrieved text labelled as data)
│   │       └── validation.py               # LLM output validation (Pydantic, allow-lists)
│   │
│   └── tests/
│       ├── unit/                           # agent nodes, routing, chunking, prompts (mocked LLM)
│       ├── integration/                    # FastAPI routes, Qdrant (test instance), RabbitMQ (test instance)
│       └── evals/                          # AI eval suites: hallucination, tool selection, routing,
│                                           #   output validation, RAG retrieval, failure recovery
│                                           #   — recorded/stubbed provider responses; never a live model
│
├── frontend/                               # ── Angular, latest stable ─────────────────────
│   ├── README.md
│   ├── package.json
│   ├── angular.json
│   ├── Dockerfile                          # frontend image (Phase 7; dev server on :4200 before that)
│   │
│   └── src/
│       ├── main.ts
│       ├── index.html
│       ├── styles.scss                     # global styles, dark/light theme tokens
│       ├── app/
│       │   ├── app.component.ts
│       │   ├── app.routes.ts               # lazy-loaded feature routes
│       │   ├── app.config.ts               # providers: HttpClient, Material, i18n, SignalR
│       │   ├── core/
│       │   │   ├── auth/                   # login, token storage, refresh, guards, interceptors
│       │   │   ├── http/                   # ApiClient (typed, versioned /api/v1), error handling
│       │   │   ├── signalr/                # ExecutionHub client (progress, approvals)
│       │   │   ├── i18n/                   # ar/en translations, RTL support, language switcher
│       │   │   ├── theme/                  # dark/light theme service + persistence
│       │   │   └── guards/                 # auth guard, permission guard, tenant guard
│       │   ├── shared/
│       │   │   ├── components/             # reusable: buttons, dialogs, tables, file-upload, citations
│       │   │   ├── pipes/
│       │   │   └── directives/
│       │   └── features/                   # one lazy-loaded folder per bounded context
│       │       ├── auth/
│       │       ├── dashboard/
│       │       ├── organizations/
│       │       ├── agents/
│       │       ├── workflows/
│       │       ├── executions/             # execution tracking, live progress, report view
│       │       ├── knowledge/              # upload, document list, versions, Q&A
│       │       ├── approvals/              # approval inbox: approve / reject / request-modification
│       │       ├── monitoring/             # audit log, metrics, health
│       │       └── settings/               # language, theme, profile, billing (scaffolding)
│       └── assets/
│           └── i18n/
│               ├── ar.json
│               └── en.json
│
├── mobile/                                 # ── Ionic + Capacitor — PHASE 7 ONLY ───────────
│   │                                       # Not created before Phase 7. Shares the frontend's
│   │                                       # API client, auth, and i18n contracts; native shell only.
│   ├── README.md                           # created in Phase 7: why Ionic, what is shared vs native
│   └── src/                                # created in Phase 7 (structure mirrors frontend/features)
│
├── infrastructure/                         # ── Docker, env, scripts ───────────────────────
│   ├── docker/
│   │   ├── api.Dockerfile                  # .NET API image (kept here; compose references it)
│   │   ├── ai-service.Dockerfile           # (or ai-service/Dockerfile — see §3, change 5)
│   │   ├── frontend.Dockerfile
│   │   ├── sqlserver/
│   │   │   └── init/                       # first-run SQL: databases, logins (local only)
│   │   ├── qdrant/
│   │   │   └── config.yaml                 # Qdrant config (local)
│   │   └── rabbitmq/
│   │       └── rabbitmq.conf               # RabbitMQ config (local)
│   ├── env/
│   │   ├── .env.example                    # every variable, with a safe example value — no real secrets
│   │   └── .env.local.example              # local-dev overrides example
│   └── scripts/
│       ├── dev-up.sh                       # docker compose up (local)
│       ├── dev-down.sh
│       ├── seed-ollama.sh                  # ollama pull nomic-embed-text:latest + qwen2.5-coder:7b
│       └── backup-local.sh                 # local SQL Server + Qdrant snapshot (Phase 8 hardening)
│
└── docs/                                   # ── this documentation ─────────────────────────
    ├── README.md                           # Phase 1 index (Arabic summary + English index)
    ├── architecture/
    │   ├── 01-architecture-proposal.md
    │   ├── 02-folder-structure.md          # this file
    │   └── 03-component-communication.md
    └── roadmap/                            # phased plan + risk register (parallel Phase 1 work)
        # Decision records (ADRs) and runbooks are added here from Phase 2 onwards.
```

---

## 3. Changes From the Initial Sketch — Each With a Reason

The task brief included a prompt sketch of the tree. The tree in §2 improves on it in the following places. Nothing else was changed.

| # | Change | Reason |
|---|---|---|
| 1 | **Added `Nexus.Architecture.Tests` and `Nexus.Security.Tests` as separate test projects** (the sketch had unit/integration/API/E2E only) | Layer-direction and tenant-isolation are architectural guarantees, not ordinary unit tests. Separate projects make them visible in test runs and impossible to lose inside a general suite — a failing isolation test must be unmissable. |
| 2 | **Split `Nexus.Infrastructure` into subfolders by concern** (`Persistence/`, `Messaging/`, `AiService/`, `Cache/`, `SignalR/`, `Logging/`, `Telemetry/`) instead of one flat folder | The sketch put all infrastructure in one place. The .NET API touches five different external systems (SQL Server, Redis, RabbitMQ, AI service, SignalR); flat layout would hide which code owns which boundary and make the .NET↔Python and cache contracts hard to review. |
| 3 | **Added `Nexus.Application/Common/Behaviours/` (MediatR pipeline) and `Common/Models/` (`Result<T>`, `PagedResult<T>`)** | Without a pipeline, validation/logging would be copy-pasted into every handler. The pipeline is where FluentValidation, structured logging, and performance timing run once for all commands/queries. |
| 4 | **Added `ai-service/app/graph/` (`state.py`, `builder.py`, `checkpoints.py`, `routing.py`) as its own package, separate from `agents/`** | Orchestration (graph, routing, checkpoints, pause/resume) is a different responsibility from agent behaviour (what one agent does). Merging them would make the graph untestable in isolation and make routing changes touch agent code. |
| 5 | **Added `ai-service/app/security/` (`injection.py`, `validation.py`) and `ai-service/app/evaluation/` (`traces.py`, `scorers.py`) as top-level packages** | Prompt-injection protection, LLM output validation, and eval traces are first-class requirements in the locked decisions, not helpers buried inside `agents/` or `tools/`. Top-level packages keep them reviewable and independently testable. |
| 6 | **Added `ai-service/app/llm/prompts.py` and `llm/models.py`** | Prompts are per-agent and per-language (Arabic/English) templates — they are configuration-like content, not logic, and must be reviewable (and translatable) without reading agent code. `models.py` is where per-agent model selection, token counting, and budgets live, so swapping `qwen2.5-coder:7b` for another model touches one file. |
| 7 | **Added `frontend/src/app/core/i18n/` with `assets/i18n/ar.json` + `en.json`, and `core/theme/`** | Language (Arabic default, per-org + per-user override) and dark/light themes are locked decisions. Without dedicated folders they would be scattered across features; a single i18n folder is where a translator or reviewer looks first. |
| 8 | **Added `frontend/src/app/core/signalr/` and `core/guards/`** | Live execution progress over SignalR and permission-based route guards are core plumbing, not feature code. Features consume them; they do not reimplement them. |
| 9 | **Added `infrastructure/env/.env.example` and `infrastructure/scripts/seed-ollama.sh`** | Secrets and model downloads are the two local-setup steps most likely to be done wrong. An example env file documents every variable in one place (with no real secrets), and a seed script makes `ollama pull nomic-embed-text:latest` + `qwen2.5-coder:7b` reproducible instead of a remembered command. |
| 10 | **Added `infrastructure/docker/` per-service config folders (`sqlserver/init/`, `qdrant/`, `rabbitmq/`) and kept the root `docker-compose.yml` at the repo root** | Compose stays at the root (standard, discoverable); per-service config lives next to the service it configures, so changing Qdrant or RabbitMQ config does not mean editing the compose file. |
| 11 | **`mobile/` is an explicit empty placeholder with a "PHASE 7 ONLY" note, not a full tree** | The sketch listed a mobile tree alongside the web tree. Creating it now would invite building it early. The placeholder records the decision (Ionic + Capacitor, after web) and the sharing rule (shares API client/auth/i18n contracts) without creating anything to build in. |
| 12 | **Added `docs/roadmap/` note and a line reserving `docs/` for ADRs and runbooks from Phase 2** | `docs/roadmap/` holds the phased plan and risk register produced as parallel Phase 1 work; the tree records that, so a later reader does not mistake it for a missing deliverable. ADRs (architecture decision records) are the Phase 2+ mechanism for recording changes to the locked decisions. |
| 13 | **Renamed the AI-service test layout to `tests/unit/`, `tests/integration/`, `tests/evals/`** (sketch: `tests/` flat) | AI evaluation (hallucination, tool selection, routing, RAG retrieval, failure recovery) is a distinct test kind with distinct fixtures (recorded/stubbed LLM responses). A flat `tests/` folder would mix evals with unit tests and hide whether eval coverage exists. |
| 14 | **Controllers live under `Controllers/V1/` and the API client is typed/versioned** | API contracts are versioned (`/api/v1/...`) by locked decision. A `V1/` folder makes a future `V2/` a parallel addition, not a rewrite, and the frontend's typed client makes a breaking contract change a compile error rather than a runtime surprise. |

---

## 4. Naming Conventions

| Area | Convention | Example |
|---|---|---|
| .NET projects | `Nexus.<Layer>` | `Nexus.Api`, `Nexus.Application`, `Nexus.Domain`, `Nexus.Infrastructure` |
| .NET namespaces | Mirror the folder path | `Nexus.Application.Knowledge.Commands` |
| Python packages | Lowercase, single word where possible | `app.graph`, `app.rag`, `app.llm` |
| Python modules | Lowercase snake_case | `chunking.py`, `vector_store.py` |
| Angular features | Lowercase, one folder per feature, lazy-loaded | `features/knowledge/`, `features/approvals/` |
| RabbitMQ queues/exchanges | `nexus.<domain>.<action>` | `nexus.executions.start`, `nexus.executions.events` |
| Qdrant collections | Decided in Phase 5; payload field is always `organization_id` | — |
| Database tables | PascalCase, plural | `KnowledgeDocuments`, `ApprovalRequests` |
| Database columns | PascalCase; tenant key always `OrganizationId` | `OrganizationId`, `CreatedAtUtc` |
| API routes | `/api/v1/<resource>` (plural, kebab-case where multi-word) | `/api/v1/knowledge-documents`, `/api/v1/executions` |
| Environment variables | `NEXUS_<SERVICE>_<NAME>` | `NEXUS_OLLAMA_URL`, `NEXUS_QDRANT_URL` |

---

## 5. What Each Phase Creates (So Nothing Is Built Early)

| Phase | Folders / files created |
|---|---|
| **1 — Architecture/Planning** | `docs/` only (this file, `01`, `03`, `README.md`). Nothing else. |
| 2 — Infrastructure/Foundation | Repo root files (`README.md`, `.gitignore`, `docker-compose.yml`), `infrastructure/`, solution + project skeletons (`backend/src/*` empty projects, `ai-service/app/main.py` + `config.py` + health route), Serilog/OpenTelemetry wiring, `docs/` ADRs begin |
| 3 — Identity/Multi-Tenancy | `backend/src/.../Identity/`, `Organizations/`, `Authorization/`, EF Core `DbContext` + migrations, JWT/refresh, `Nexus.Security.Tests` isolation tests |
| 4 — Agent Engine | `ai-service/app/graph/`, `agents/`, `llm/`, `tools/`, `evaluation/`; `backend/.../Agents/`; eval suites |
| 5 — Memory/RAG | `ai-service/app/rag/`, `memory/`; `backend/.../Knowledge/` + `Memory/`; Qdrant collections |
| 6 — Workflow Engine | `backend/.../Workflows/`, `Executions/`, `Approvals/`; `graph/checkpoints.py` + approval interrupts; SignalR progress |
| 7 — Frontend/Mobile | `frontend/` (full tree), then `mobile/` |
| 8 — Production Readiness | `infrastructure/scripts/backup-local.sh`, hardening, E2E suite, deployment packaging |

If a phase needs a folder earlier than this table says, the phase records the reason in its handover — it does not silently create it.

---

## 6. Approval Checklist for This Document

Mohamed — approving this document means agreeing to:

- [ ] The repository layout in §2 (one repo: `backend/`, `ai-service/`, `frontend/`, `mobile/` placeholder, `infrastructure/`, `docs/`).
- [ ] The Clean Architecture split (`Nexus.Api` / `Nexus.Application` / `Nexus.Domain` / `Nexus.Infrastructure`) with one folder per bounded context in Application and Domain.
- [ ] The AI-service split (`graph/` vs `agents/` vs `llm/` vs `tools/` vs `rag/` vs `memory/` vs `security/` vs `evaluation/`).
- [ ] The 14 changes in §3, each for its stated reason.
- [ ] That `mobile/` stays an empty placeholder until Phase 7, and that Phase 1 creates `docs/` only.
