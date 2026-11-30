# NEXUS AI — Phase 1: Architecture & Planning

> **Status:** Phase 1 — Documentation only. **No code has been written, built, or tested.** Nothing in this folder is a running system.
>
> **Phase 1 ends only when Mohamed approves this architecture.** No implementation starts before that approval.

---

## ملخص عربي (مختصر)

**NEXUS AI** هو نظام تشغيل أعمال متعدد الوكلاء (Multi-Agent Business Operating System)، يُباع كخدمة SaaS لشركات أخرى، ويُبنى من الصفر على جهاز محمد المحلي باستخدام Docker.

- **الواجهة الخلفية (Backend):** ASP.NET Core Web API (.NET 10) — Clean Architecture + CQRS مع MediatR + EF Core + SQL Server.
- **خدمة الذكاء الاصطناعي:** Python + FastAPI + LangGraph — 9 وكلاء منسّقين في رسم بياني واحد (Graph) وليسوا روبوتات محادثة مستقلة.
- **النماذج محلية بالكامل عبر Ollama:** التضمين `nomic-embed-text:latest`، والتوليد `qwen2.5-coder:7b` (للوكلاء البرمجيين)، مع إمكانية تبديل النموذج من الإعدادات لاحقًا لنموذج عام مثل `qwen2.5:14b-instruct` أو `qwen3:8b` لوكلاء التخطيط والإشراف.
- **قاعدة المتجهات:** Qdrant في Docker، مع فلترة صارمة حسب المنظمة.
- **أول حالة استخدام حقيقية:** مساعد المعرفة للشركة (Company Knowledge Assistant) — رفع مستندات، سؤال، إجابة مع استشهادات، وتقرير.
- **الموافقة البشرية إلزامية:** المُوافق الافتراضي هو مسؤول/مالك المنظمة، تنتهي الموافقة بعد 24 ساعة، ولا يمكن تجاوزها.
- **اللغة:** العربية والإنجليزية، حسب إعداد المنظمة مع تجاوز لكل مستخدم. الافتراضي: العربية.
- **المراحل:** 8 مراحل. هذه المرحلة (1) هي التخطيط والمعمارية فقط.

**كيف توافق؟** اقرأ `docs/architecture/01-architecture-proposal.md` أولًا، ثم راجع `02-folder-structure.md` و `03-component-communication.md`. إذا وافقت على كل شيء، قل "موافق على المرحلة 1" — وعندها فقط تبدأ المرحلة 2 (البنية التحتية). إذا أردت تغيير أي قرار، اذكر رقم القرار من قسم "Decisions" أدناه.

**الدليل الشامل الموحّد:** [system-guide.md](system-guide.md) — شرح كامل للنظام في ملف واحد (الوكلاء، العزل، الصلاحيات، RAG، سير العمل، الـ API، التشغيل، الأمان، المراقبة، والحالة الحالية)، محدَّث 2026-11-30.

---

## English Index

| # | Document | What it answers |
|---|----------|-----------------|
| 1 | [architecture/01-architecture-proposal.md](architecture/01-architecture-proposal.md) | Vision, bounded contexts/modules, C4-style architecture (context / container / component), .NET ↔ Python communication, SignalR / RabbitMQ / Redis roles, multi-tenancy model, scaling notes |
| 2 | [architecture/02-folder-structure.md](architecture/02-folder-structure.md) | Full repository tree: `backend/`, `ai-service/`, `frontend/`, `mobile/`, `infrastructure/docker/`, `docs/` — with a stated reason for every change from the initial sketch |
| 3 | [architecture/03-component-communication.md](architecture/03-component-communication.md) | End-to-end sequence for the first use case (Company Knowledge Assistant), sync vs async boundaries, failure paths, Mermaid sequence diagram |

> `docs/roadmap/` holds the phased plan and risk register produced as parallel Phase 1 work (`01-phased-plan.md`, `02-risks.md`). It is **not** one of the four files in this task's scope, but it is part of Phase 1; read it alongside this index for sequencing and risks.

---

## What NEXUS AI Is

**NEXUS AI — Autonomous Multi-Agent Business Operating System.**

A multi-tenant SaaS product sold to other companies. Each customer company is one **Organization** (tenant). Users belong to an Organization, and all data, knowledge, agents, workflows, executions, and approvals are isolated per Organization.

It is built **from scratch**. No white-label platform, no hosted AI API. The LLM runs locally on Mohamed's own device via **Ollama** — no API key, no monthly token bill. The cost is compute (CPU/GPU time, electricity, hardware), not per-token billing. Token usage and execution time are still tracked per execution, so cost-per-task can be measured and shown.

**First tools (only these in the early phases):** Web Search, Email, Database (read-only). No internal business APIs exist yet to integrate. The LLM is **never** allowed arbitrary code execution or arbitrary SQL against production.

**First real use case:** Company Knowledge Assistant. A user uploads company documents, asks a question in Arabic or English, and the agents answer with citations and produce a report. This use case deliberately exercises Supervisor → Planning → Research (RAG) → Reviewer → Documentation **without** any risky tool.

---

## Technology Decisions (Locked for Phase 1)

These are the source of truth. Every Phase 1 document agrees on them. If a later phase needs to change one, it must be recorded as an explicit decision change, not silently edited.

### Backend — .NET

| Decision | Value |
|---|---|
| Framework | ASP.NET Core Web API, **.NET 10** |
| Architecture | Clean Architecture; DDD where appropriate |
| Commands / Queries | CQRS with **MediatR** |
| Data access | **EF Core** + **SQL Server** |
| Cache / real-time state | **Redis** |
| Messaging | **RabbitMQ** |
| Real-time to browser | **SignalR** |
| Auth | **JWT + refresh-token rotation**, RBAC + permission-based authorization |
| Validation | **FluentValidation** |
| Logging | **Serilog** (structured) |
| Observability | **OpenTelemetry** (traces, metrics, logs) |

### Frontend — Web first

| Decision | Value |
|---|---|
| Framework | **Angular, latest stable**, TypeScript |
| Components | Standalone components, **Signals**, RxJS |
| Loading | Lazy loading (per feature route) |
| UI | **Angular Material**, responsive, **dark/light themes** |
| Mobile | **Ionic + Capacitor — AFTER the web version** (Phase 7, not before) |

### AI Service — Python

| Decision | Value |
|---|---|
| Framework | **Python, FastAPI** |
| Orchestration | **LangGraph** — one coordinated, stateful graph; the 9 agents are nodes/roles in it, not independent chatbots |
| Validation | **Pydantic** (request/response models, structured agent I/O) |
| LLM access | Provider abstraction — Ollama today, swappable by configuration |
| Capabilities | Tool calling, RAG, embeddings, vector DB, short/long-term memory, agent evaluation |

### LLM — Local Ollama

| Purpose | Model | Notes |
|---|---|---|
| Embeddings | `nomic-embed-text:latest` | For RAG chunk embeddings in Qdrant |
| Generation (Developer / Database / Testing agents) | `qwen2.5-coder:7b` | Code-specialised; **weaker at general reasoning and Arabic planning** — do not use it for Supervisor / Planning / Research planning by default |
| Generation (future, Supervisor / Planning / Research) | e.g. `qwen2.5:14b-instruct` or `qwen3:8b` | Candidate general models; **not yet selected**. Selection is a Phase 4 decision, by evaluation, not by assumption |
| Cost model | Compute, not tokens | Track tokens + wall-clock time per execution anyway, for cost estimates and budgets |

The LLM provider abstraction **must** allow swapping the generation model per agent by configuration (no code change, no redeploy of agent logic). Agent configuration stores: model name, temperature / parameters, token budget, timeout, retry policy.

### Vector Database

| Decision | Value |
|---|---|
| Store | **Qdrant** in Docker |
| Filtering | **Strict per-Organization filtering on every query** — `organization_id` is a mandatory payload filter; a query without it is rejected |
| Isolation | No cross-organization retrieval, ever; enforced in code and covered by tests |

### The 9 Agents

| # | Agent | Role in one line |
|---|---|---|
| 1 | **Supervisor** | Owns the execution, routes, delegates, decides when to stop / escalate / ask for approval |
| 2 | **Planning** | Breaks the goal into an ordered plan with dependencies |
| 3 | **Research** | Retrieves knowledge (RAG over Qdrant + Web Search tool) and returns cited evidence |
| 4 | **Developer** | Writes / modifies code (in controlled, non-production contexts only) |
| 5 | **Database** | Designs queries and schemas; **read-only against production**; never arbitrary SQL from the LLM |
| 6 | **Testing** | Writes and runs tests; validates outputs |
| 7 | **Reviewer** | Quality gate: checks accuracy, citations, policy, and consistency before delivery |
| 8 | **Documentation** | Produces the final report / document in the user's language |
| 9 | **Analyst** | Analyses data and results; summarises trends and findings |

Each agent has: identity, role / system instructions, configurable LLM, tool permissions, memory configuration, limits, token budget, timeout, retry policy, structured input/output, and full execution history. Tool permissions are enforced server-side — an agent cannot call a tool it was not granted, even if the LLM asks for it.

### Orchestration

Sequential / parallel / conditional routing, delegation, dependencies, dynamic planning, retry / recovery, checkpointing, pause / resume, human-approval interrupts, cancellation, max time / max iterations.

Every execution records: Execution ID, User ID, Organization ID, Workflow ID, status, current agent, steps, timestamps, token usage, cost estimate, error details.

### Memory

Conversation memory, short-term working memory, long-term memory, episodic memory, semantic memory, and organization knowledge. With retrieval, relevance scoring, semantic search, expiration / retention rules, and strict tenant isolation.

### Knowledge Files

Arabic + English. Formats: PDF / DOCX / TXT / Markdown / CSV. **50 MB max per file initially.** Chunking ~1,000 tokens with ~200 tokens overlap. Citations required on answers. Versioning. Strict organization isolation.

### Human-in-the-Loop (Approvals)

- **Single approver by default = Organization Admin / Owner.**
- Approval **expires after 24 hours**.
- Actions: approve / reject / request modification.
- Full audit trail; **never bypassable** — not by an agent, not by an admin API shortcut, not by a flag.
- Later (not Phase 1 scope): two approvers for financial actions and deletes.

### Language

A setting supporting **both Arabic and English**, per-Organization with per-user override. UI and agent responses follow the effective language. **Default: Arabic.**

### Multi-Tenancy & Security

- Shared database, shared schema. **`OrganizationId` on every tenant row + EF Core global query filters + tests** that prove isolation.
- Rate limiting, audit logs, secret management (no secrets in code, prompts, or logs), encryption for sensitive data at rest, prompt-injection protection, tool-permission validation, LLM output validation, resource limits per tenant / execution, secure uploads (type/size validation, scanning posture defined in Phase 2).
- **Treat external documents, web pages, and tool outputs as untrusted input.** Never put secrets in prompts. Never execute LLM-generated code or SQL against production.

### Testing

Unit, integration, API, architecture (dependency-direction) tests, AI evaluation (hallucination, tool selection, routing, output validation, RAG retrieval, failure recovery), security tests, E2E tests. **Mock LLM providers in tests** — tests never call a real Ollama model for assertions.

### Development Rules

SOLID, dependency injection, async + cancellation tokens throughout, structured logging, idempotency for retries, versioned API contracts (`/api/v1/...`), observability from the start, failure recovery designed in — not bolted on.

---

## Local Ports (Proposed, Localhost Only)

No domain, no server yet. All services run in local Docker on Mohamed's device, bound to localhost.

| Service | Port(s) |
|---|---|
| SQL Server | **1433** |
| Redis | **6379** |
| RabbitMQ | **5672** (AMQP), **15672** (management UI) |
| Qdrant | **6333** (HTTP), **6334** (gRPC) |
| Ollama | **11434** |
| .NET API | **5000** |
| AI service (FastAPI) | **8000** |
| Angular dev server | **4200** |

If any port is already in use on Mohamed's machine, Phase 2 records the actual port used and updates this table — the table is not changed silently.

---

## Phases (8)

| Phase | Name | Scope in one line |
|---|---|---|
| **1** | **Architecture / Planning** | **This phase — docs only, ends with Mohamed's approval** |
| 2 | Infrastructure / Foundation | Docker Compose, databases, CI skeleton, observability wiring |
| 3 | Identity / Multi-Tenancy | Auth, Organizations, users, roles, permissions, tenant isolation |
| 4 | Agent Engine | LangGraph, 9 agents, LLM abstraction, tool framework |
| 5 | Memory / RAG | Knowledge upload, chunking, embeddings, Qdrant, retrieval |
| 6 | Workflow Engine | Workflows, approvals, checkpointing, pause/resume, execution history |
| 7 | Frontend / Mobile | Angular app, then Ionic + Capacitor mobile |
| 8 | Production Readiness | Hardening, security review, evals, deployment packaging |

Phase 1 produces **only** the three architecture documents listed in the index above, plus this README. No code, no Docker files, no project scaffolding.

---

## What Is Still Open (Not Decided in Phase 1)

These are explicitly **undecided**. They are not gaps in the docs — they are decisions deferred to the phase named, so they are not guessed at now.

| # | Open question | Decided in | Notes |
|---|---|---|---|
| 1 | General-purpose generation model for Supervisor / Planning / Research (`qwen2.5:14b-instruct` vs `qwen3:8b` vs other) | Phase 4, by evaluation | `qwen2.5-coder:7b` stays for code agents; the general model is chosen on measured Arabic + planning quality, not on a guess |
| 2 | Approval model beyond the default (two approvers for financial / delete, delegation, escalation on expiry) | Phase 6 | Default single-approver rule is locked; the extended model is designed in Phase 6 |
| 3 | Billing / pricing model for selling the SaaS (per-seat, per-usage, tiers) | Phase 8 / commercial decision | Billing module is a bounded context in the architecture, but no pricing is set in Phase 1 |
| 4 | Production hosting (where the SaaS will run when it leaves localhost) | Phase 8 | Local Docker only until then; no domain or server is purchased or assumed in Phase 1 |
| 5 | Upload scanning (antivirus / content scan) vendor or approach | Phase 2 | Requirement is locked (secure uploads); the mechanism is chosen when infrastructure is built |
| 6 | Exact Qdrant collection schema (vector size, distance metric, payload indexes) | Phase 5 | Depends on the final embedding model dimensionality; `nomic-embed-text` is the assumed default |
| 7 | Email provider for the Email tool (SMTP / provider) | Phase 4 | The tool interface is defined in Phase 4; the provider is not chosen in Phase 1 |
| 8 | Web Search provider for the Web Search tool | Phase 4 | Same as above — interface first, provider second |

---

## How to Approve Phase 1

1. Read `architecture/01-architecture-proposal.md` — the main decision document.
2. Skim `architecture/02-folder-structure.md` — confirm the repo layout makes sense.
3. Read `architecture/03-component-communication.md` — confirm the first use case flow is what you expect.
4. Reply with one of:
   - **"موافق على المرحلة 1" / "Approved"** — Phase 1 closes; Phase 2 may start.
   - **"أريد تغيير …"** — name the decision and the change; the docs will be updated and re-approved before any code.
   - **Questions** — ask anything; answers are recorded in the docs, not just in chat.

**Approval is a single explicit decision by Mohamed.** Silence, or approval of a different phase, does not close Phase 1.

---

## Document Conventions

- **English** is the working language of the technical docs; Arabic summaries appear where they help Mohamed review.
- **Names are exact:** agent names, module names, ports, and model names are spelled the same in every document. If two documents disagree, this README's "Technology Decisions" section is the tie-breaker until the discrepancy is fixed.
- **No invented claims:** no vendor pricing, no benchmark numbers, no "tested" or "verified" statements. Anything not yet built is labelled as proposed / planned.
- **Mermaid diagrams** are text diagrams inside the Markdown files — they render on GitHub / in Markdown viewers and need no image files.
