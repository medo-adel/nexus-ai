# NEXUS AI — Phased Plan (Phases 1–8)

> **Status (updated 2026-11-29, after the Phases 3–8 build run):** Phase 1 is approved and done (docs). Phases 2–8 are **BUILT, not yet verified as a running stack** — see the per-phase status table below. No dates are committed in this document. Sequencing and relative effort are given instead of calendar dates.
>
> | Phase | Status 2026-11-29 | What "done" still requires |
> |---|---|---|
> | 1 Architecture / Planning | **Done** (approved by Mohamed) | — |
> | 2 Infrastructure / Foundation | Built; device verification pending | C1–C7 on Mohamed's device (dotnet build/test, docker compose up, Ollama smoke calls) — incl. the 2026-11-29 `using Xunit;` fix, re-run to confirm |
> | 3 Identity / Multi-Tenancy | Built; device verification pending | `dotnet build/test` (63 tests), `dotnet ef database update`, register org + login + refresh + cross-tenant 403 check |
> | 4 Agent Engine | Built; device verification pending | `dotnet build/test` (89 tests total), scripted multi-agent task end-to-end, approval interrupt flow, live-model evals for the general-model decision |
> | 5 Memory / RAG | Built; device verification pending | Qdrant vector-size check (expect 768), seeded first-use-case run (Arabic + English, leakage + unanswerable + versioning checks) |
> | 6 Workflow Engine | Built; device verification pending | Defined workflow end-to-end, resume-after-restart, two-approver proof, retry-without-duplication, cancellation |
> | 7 Frontend / Mobile | Built; device verification pending | `npm install/build/test` (web + mobile), Playwright browser install + E2E (never executed here), first-use-case + approval flows in the browser, mobile on LAN |
> | 8 Production Readiness | Built; device verification pending | Full device run (§3 of `docs/handover/phases3-8.md`): tests, backup/restore rehearsal, perf measurement, alert drill, prod compose |
>
> **A phase is "done" only when its device verification passes on Mohamed's Windows device.** Full consolidated handover: `docs/handover/phases3-8.md`.
>
> **Product:** NEXUS AI — Autonomous Multi-Agent Business Operating System, multi-tenant SaaS to sell to other companies. Built from scratch. Local Docker on Mohamed's device, localhost, no domain/server yet.
>
> **Guiding rule:** Quality over speed — correct work, correct performance, correct design. No fake implementations, no critical TODOs. Phase 1 ends with Mohamed's approval before any code is written.

## Locked technical baseline (applies to all phases)

| Area | Decision |
|---|---|
| Backend | ASP.NET Core Web API (.NET 10), Clean Architecture, CQRS with MediatR, EF Core, SQL Server, Redis, RabbitMQ, SignalR, JWT + refresh-token rotation, RBAC + permission-based auth, FluentValidation, Serilog, OpenTelemetry |
| Frontend | Angular latest stable, TypeScript, standalone components, Signals, RxJS, lazy loading, Angular Material, dark/light themes. Mobile (Ionic + Capacitor) AFTER web |
| AI service | Python, FastAPI, LangGraph, Pydantic, LLM provider abstraction, tool calling, RAG, embeddings, vector DB, memory, agent evaluation |
| LLM | LOCAL Ollama only. Embeddings: `nomic-embed-text:latest`. Generation: `qwen2.5-coder:7b`. Abstraction must allow swapping the generation model by config; future general model e.g. `qwen2.5:14b-instruct` or `qwen3:8b` for Supervisor / Planning / Research. No API key, no monthly token cost; cost is compute |
| Vector DB | Qdrant in Docker, strict per-organization filtering |
| First tools | Web Search, Email, Database (read-only). No internal business APIs yet. Never allow LLM arbitrary code/SQL against production |
| Human-in-the-loop | Single approver by default = Organization Admin/Owner; approval expires 24h; approve / reject / request-modification; full audit; never bypass. Later: two approvers for financial / delete actions |
| Language | Arabic AND English, per-organization + per-user override. Default: Arabic |
| Knowledge files | Arabic + English, PDF / DOCX / TXT / Markdown / CSV, 50 MB max per file, chunking ~1000 tokens with ~200 overlap, citations, versioning, strict org isolation |
| First use case | Company Knowledge Assistant — upload docs, ask a question, answer with citations + report |
| Agents (9) | Supervisor, Planning, Research, Developer, Database, Testing, Reviewer, Documentation, Analyst — one coordinated stateful LangGraph, not independent chatbots |
| Orchestration | Sequential / parallel / conditional routing, delegation, dependencies, retry / recovery, checkpointing, pause / resume, human-approval interrupts, cancellation, max time / iterations. Every execution records: Execution ID, User ID, Org ID, Workflow ID, status, current agent, steps, timestamps, token usage, cost estimate, error details |
| Memory | Conversation, short-term working, long-term, episodic, semantic, org knowledge; retention policies, tenant isolation |
| Security | Multi-tenant isolation (shared DB, shared schema, `OrganizationId` + EF Core query filters + tests), rate limiting, audit logs, encryption, prompt-injection protection, treat external docs / web / tool outputs as untrusted, never put secrets in prompts |
| Testing | Unit, integration, API, architecture, AI eval (hallucination, tool selection, routing, output validation, RAG retrieval, failure recovery), security, E2E. Mock LLM providers |
| Dev rules | SOLID, DI, async + cancellation tokens, structured logging, idempotency for retries, versioned API contracts, observability, failure recovery |
| Proposed local ports | SQL Server 1433, Redis 6379, RabbitMQ 5672 / 15672, Qdrant 6333 / 6334, Ollama 11434, .NET API 5000, AI service 8000, Angular 4200 |

---

## Phase 1 — Architecture / Planning (docs only)

**Relative effort:** Small in calendar terms, large in consequence — every later phase depends on these decisions being written down and approved. Already in progress.

### Goal
Produce a complete, internally consistent architecture and plan that Mohamed can approve before any code exists, so that Phases 2–8 execute against written decisions instead of assumptions.

### Deliverables
- `docs/roadmap/01-phased-plan.md` (this file) — Phases 1–8 with scope, exit criteria, dependencies, and explicit exclusions.
- `docs/roadmap/02-risks.md` — architectural risks with likelihood / impact / mitigation, plus open questions for Mohamed.
- Architecture decision record(s) covering: Clean Architecture layering, CQRS + MediatR conventions, multi-tenancy model (shared DB, shared schema, `OrganizationId` + EF Core query filters), LLM provider abstraction, Qdrant per-organization filtering, LangGraph single-graph design for the 9 agents, human-in-the-loop approval model, and the local Docker topology with the proposed ports above.
- API contract conventions: versioning scheme, error format, pagination, idempotency rules for retries, authentication/authorization model (JWT + refresh-token rotation, RBAC + permission-based auth).
- Data model outline: organizations, users, roles/permissions, knowledge files/chunks, executions, approvals, audit log, memory records — with tenant-isolation rules stated per entity.
- First-use-case specification: Company Knowledge Assistant end-to-end flow (upload → chunk → embed → retrieve → answer with citations → report), including the 50 MB limit, ~1000-token chunks with ~200 overlap, and citation requirements.
- Testing strategy: what is tested at each level (unit, integration, API, architecture, AI eval, security, E2E) and how LLM providers are mocked.

### Exit criteria / Definition of done
- All documents above exist, are mutually consistent, and use the locked decisions in the table above (same model names, ports, limits, agent names).
- No document claims anything is built, running, or tested.
- No calendar dates are committed anywhere.
- Mohamed has reviewed and approved the plan — explicitly. No code starts without that approval.

### Dependencies
- Mohamed's answers to the open questions in `02-risks.md` where a decision blocks a later phase (notably: device hardware specs for Ollama sizing, and the choice of a future general model — these do not block Phase 1 itself, but they must be recorded as open).
- None on code or infrastructure — this phase is docs only.

### EXPLICITLY NOT in this phase
- No code, no repositories, no Docker Compose files, no database, no UI, no Ollama/Qdrant installation, no prototype agents.
- No vendor selection beyond what is already locked (Ollama, Qdrant, SQL Server, Redis, RabbitMQ).
- No pricing, billing, or go-to-market decisions (those are open questions, not Phase 1 deliverables).

---

## Phase 2 — Infrastructure / Foundation

**Relative effort:** Medium. Foundational — mistakes here are expensive to fix later, so verification matters more than speed.

### Goal
A local Docker environment on Mohamed's device where every locked service runs, talks to the others, and is observable — with nothing yet built on top of it except health checks and skeleton services.

### Deliverables
- Docker Compose topology for: SQL Server (1433), Redis (6379), RabbitMQ (5672 / 15672), Qdrant (6333 / 6334), Ollama (11434), .NET API skeleton (5000), AI service skeleton (8000), Angular skeleton (4200).
- Ollama with `nomic-embed-text:latest` and `qwen2.5-coder:7b` pulled locally and responding to health checks; model-swap-by-config proven at the abstraction boundary (config change only, no code change to swap the generation model).
- Skeleton .NET 10 Web API (Clean Architecture folder structure, Serilog, OpenTelemetry, health endpoints) and skeleton FastAPI AI service (Pydantic models, health endpoints) — both returning health status only.
- Shared conventions implemented once: structured logging, correlation IDs, error format, configuration/secrets handling (no secrets in code, prompts, or logs).
- Local development runbook: how to start/stop/reset the stack, where logs live, how to verify each service is healthy.

### Exit criteria / Definition of done
- `docker compose up` brings up every service; each health endpoint returns healthy; the API can reach SQL Server, Redis, RabbitMQ, Qdrant, and Ollama; the AI service can reach Ollama and Qdrant.
- An embedding call through `nomic-embed-text:latest` and a generation call through `qwen2.5-coder:7b` both succeed locally and are logged with token usage.
- No business feature exists yet; skeletons only.
- Verified on Mohamed's actual device (not only on a reference machine), because Ollama performance depends on his hardware.

### Dependencies
- Phase 1 approved.
- Mohamed's device hardware specs known (see open questions in `02-risks.md`) — Ollama model performance cannot be judged without them.

### EXPLICITLY NOT in this phase
- No authentication, no multi-tenancy, no agents, no RAG, no workflows, no frontend screens beyond the Angular skeleton.
- No production deployment, no domain, no TLS, no CI/CD pipeline (that is Phase 8).
- No external LLM provider integration — Ollama only.

---

## Phase 3 — Identity / Multi-Tenancy

**Relative effort:** Medium-large. This is the security-critical phase; it must be right before any tenant data exists.

### Goal
Organizations, users, roles, and permissions that enforce tenant isolation at the data layer — so that no user can ever see another organization's data, by design and by test.

### Deliverables
- Organization, user, role, and permission model with RBAC + permission-based authorization; Organization Admin/Owner role defined as the default single approver for human-in-the-loop.
- JWT authentication + refresh-token rotation; login, logout, token refresh, password handling per the approved conventions.
- Multi-tenancy enforcement: `OrganizationId` on every tenant-owned entity, EF Core global query filters, and a test suite that proves cross-tenant reads/writes are rejected (including direct repository-level attempts, not only API-level).
- Audit logging for identity and tenant events (login, role change, org membership change).
- Rate limiting (per user and per organization) and basic abuse protection.
- Language setting: per-organization default + per-user override, default Arabic; the setting is stored and honoured by the API (UI strings come in Phase 7).

### Exit criteria / Definition of done
- A user in Organization A cannot read, list, or modify any Organization B record through any API endpoint, and the isolation tests fail if a query filter is removed (i.e. the tests genuinely guard the filter, they do not merely pass alongside it).
- Refresh-token rotation works: a rotated token cannot be reused; expired/revoked tokens are rejected.
- Permission checks are enforced server-side on every endpoint; no endpoint relies on the frontend to hide unauthorized actions.
- Audit log records who did what, when, in which organization.

### Dependencies
- Phase 2 infrastructure healthy (SQL Server, Redis, API skeleton).
- Phase 1 identity and tenancy decisions approved.

### EXPLICITLY NOT in this phase
- No agents, no knowledge upload, no RAG, no workflows.
- No billing logic: no pricing, no subscription management, no per-tenant quota enforcement (pricing model is still an open question). The billing tables (`plans`, `subscriptions`, `usage_records`, `invoices`) are designed in Phase 1 as schema scaffolding only, and per-execution token/time recording (observability, from Phase 4) is not billing logic.
- No social / external identity providers (no Google/Microsoft login unless Mohamed later decides otherwise).
- No two-approver rule yet — that is a later extension of the approval model (see Phase 6).

---

## Phase 4 — Agent Engine

**Relative effort:** Large. The core of the product; expect the most iteration here, especially around the 7B model's reasoning limits.

### Goal
One coordinated, stateful LangGraph containing all 9 agents — Supervisor, Planning, Research, Developer, Database, Testing, Reviewer, Documentation, Analyst — that can execute a task end-to-end with delegation, routing, retries, and human-approval interrupts, against the local Ollama models.

### Deliverables
- LangGraph single-graph implementation: nodes for the 9 agents, Supervisor-led routing (sequential / parallel / conditional), delegation, and dependency handling.
- LLM provider abstraction (Ollama provider first) with per-agent model selection by config, so Supervisor / Planning / Research can later move to a general model (`qwen2.5:14b-instruct` or `qwen3:8b`) without code changes.
- Tool layer, first tools only: Web Search, Email, Database (read-only). Tool-calling contracts, input validation, output validation, and per-tool timeouts. Explicit guard: the LLM never issues arbitrary code or SQL against production.
- Execution records for every run: Execution ID, User ID, Org ID, Workflow ID, status, current agent, steps, timestamps, token usage, cost estimate (compute-based), error details.
- Human-in-the-loop interrupts: approval request → single approver (Organization Admin/Owner) → approve / reject / request-modification; approval expires after 24h; expiry is handled as a defined outcome (not a hang); full audit trail; no bypass path.
- Retry / recovery, cancellation, max time / max iterations limits, structured logging and OpenTelemetry traces per execution.
- Prompt-injection defences for this layer: external tool outputs treated as untrusted data (never as instructions), secrets never placed in prompts, output validation before any tool call with side effects.
- AI evaluation harness (mock LLM providers): hallucination checks, tool-selection accuracy, routing correctness, output validation, failure-recovery behaviour.

### Exit criteria / Definition of done
- A scripted multi-agent task runs end-to-end through Supervisor → Planning → Research → (relevant worker agents) → Reviewer → Documentation, with the execution record complete and inspectable at every step.
- A human-approval interrupt pauses the graph, waits, and resumes correctly on approve; reject and request-modification both terminate/redirect the run as specified; a 24h-expired approval does not leave the execution hanging.
- Tool-selection eval and routing eval pass against the defined cases; failure-recovery eval passes (a failing tool call retries within limits, then fails cleanly with error details recorded).
- No agent can invoke a tool outside its declared set; no agent can run arbitrary SQL/code against production — proven by test, not by prompt wording alone.

### Dependencies
- Phase 3 identity/multi-tenancy (every execution is scoped to an Org ID and User ID).
- Phase 2 Ollama + Qdrant healthy (Qdrant is used for retrieval in Phase 5, but the AI service's connection to it is proven here or in Phase 2).
- Acceptance that `qwen2.5-coder:7b` is weaker at general reasoning and Arabic planning: Supervisor/Planning/Research prompts and task decomposition must be designed for that limit, and the model-swap path must be ready (see `02-risks.md`).

### EXPLICITLY NOT in this phase
- No RAG / knowledge-base retrieval (Phase 5), no long-term/episodic memory (Phase 5).
- No workflow definitions, scheduling, or reusable workflow templates (Phase 6).
- No frontend agent UI (Phase 7) — execution inspection is via API/logs in this phase.
- No additional tools beyond Web Search, Email, Database (read-only); no internal business APIs.
- No two-approver rule yet.

---

## Phase 5 — Memory / RAG (Company Knowledge Assistant)

**Relative effort:** Large. This phase delivers the first use case, so retrieval quality is the acceptance bar.

### Goal
The Company Knowledge Assistant: an organization uploads its documents, asks questions in Arabic or English, and gets answers with citations — plus a report — grounded only in that organization's own documents.

### Deliverables
- Knowledge-file ingestion: PDF / DOCX / TXT / Markdown / CSV, 50 MB max per file, language detection (Arabic/English), text extraction, chunking ~1000 tokens with ~200 overlap, embedding via `nomic-embed-text:latest`, storage in Qdrant with strict per-organization filtering (`OrganizationId` on every point, filter applied on every query — never optional).
- File versioning: re-upload creates a new version; old chunks are superseded, not mixed into answers; version is recorded on citations.
- Retrieval: per-organization filtered search, relevance ranking, citation mapping from answer sentences back to source file + chunk; answers must cite sources, and must say when the documents do not contain an answer (no invented citations).
- Memory systems: conversation memory, short-term working memory, long-term memory, episodic memory, semantic memory, org knowledge — each with retention policies and tenant isolation stated and enforced.
- Report generation: the Documentation/Analyst agents produce a structured report from a Q&A session (question, answer, citations, sources used), exportable in the formats the API supports at this stage.
- RAG evaluation harness: retrieval precision/recall on a seeded Arabic + English document set, citation accuracy, hallucination rate on unanswerable questions, per-organization leakage checks (a query in Org A never retrieves Org B chunks).
- Prompt-injection hardening for ingested content: uploaded documents are treated as untrusted data; instructions embedded in documents must not change agent behaviour.

### Exit criteria / Definition of done
- Seeded test: the same question asked in Arabic and in English against the same seeded documents returns grounded, cited answers in the question's language, from the correct organization only.
- Unanswerable-question test: when the documents do not contain the answer, the assistant says so instead of inventing one — measured by the eval harness, not by inspection of one example.
- Leakage test: cross-organization retrieval returns nothing, at the Qdrant filter level and at the API level.
- A 50 MB file is accepted; a larger file is rejected with a clear error; chunking parameters (~1000 / ~200) are verified on sample Arabic and English documents.
- The first use case works end-to-end through the API: upload → ask → cited answer → report.

### Dependencies
- Phase 4 agent engine (Research, Documentation, Analyst agents; Supervisor routing; execution records).
- Phase 3 tenant isolation (org-scoped ingestion and retrieval depend on it).
- Phase 2 Qdrant + Ollama embeddings healthy.

### EXPLICITLY NOT in this phase
- No workflow engine (Phase 6), no scheduled or recurring knowledge tasks.
- No frontend upload/Q&A screens (Phase 7) — API-level first.
- No additional file types beyond PDF / DOCX / TXT / Markdown / CSV, no OCR for scanned documents (unless Mohamed later decides otherwise).
- No cross-organization or shared knowledge bases — org isolation is absolute.

---

## Phase 6 — Workflow Engine

**Relative effort:** Medium-large. Builds on the agent engine; the risk here is state and resume complexity, not new model capability.

### Goal
Reusable, durable workflows built on the Phase 4 agent graph: defined once, executed many times, with checkpointing, pause/resume, scheduling hooks, and the full approval model including the later two-approver rule for financial/delete actions.

### Deliverables
- Workflow definitions: steps, agent assignment per step, dependencies, sequential / parallel / conditional routing, inputs/outputs, timeouts, retry policies, max time / iterations.
- LangGraph checkpointing: durable checkpoints so a workflow can pause (including on a human-approval interrupt), resume after restart, and be cancelled cleanly; checkpoint state is per-execution and per-organization.
- Human-approval interrupts in workflows, including the extended rule: two approvers for financial / delete actions (in addition to the default single Organization Admin/Owner approver); 24h expiry; approve / reject / request-modification; full audit; never bypass.
- Execution history and inspection: list/filter executions by org, user, workflow, status; full step history, timestamps, token usage, cost estimate, error details per execution.
- Idempotency for retries: re-running a step after a failure does not duplicate side effects (email sent twice, record created twice).
- Failure recovery: step failure → defined retry → escalation or clean failure with error details; workflow-level cancellation stops in-flight agent work.
- Workflow evaluation: routing, dependency, retry, checkpoint/resume, and approval-interrupt cases covered by tests, including resume-after-restart.

### Exit criteria / Definition of done
- A defined workflow executes end-to-end, pauses on an approval interrupt, resumes after the approval, and completes with a complete execution record.
- A workflow interrupted by a service restart resumes from its checkpoint instead of restarting from scratch (proven by test, not assumed).
- A two-approver financial/delete step cannot complete with one approval; the audit log shows both decisions.
- A retried step does not duplicate its side effects.
- Cancellation terminates the execution and records the cancelled status with timestamps.

### Dependencies
- Phase 4 agent engine and execution records.
- Phase 5 memory/RAG only insofar as workflows use knowledge retrieval; the engine itself does not depend on Phase 5.
- Phase 3 approvals and audit logging.

### EXPLICITLY NOT in this phase
- No frontend workflow builder (Phase 7) — definitions are API/contract-level in this phase.
- No scheduled/cron execution unless it is part of the approved workflow definition scope; if scheduling is added, it is defined here as a contract, not as a separate product.
- No new agents and no new tools beyond the Phase 4 set.
- No billing logic for workflows: no pricing, no quota enforcement, no invoice generation (pricing model still open). Per-execution token/time recording continues as observability from Phase 4 and feeds `usage_records`; that recording is not billing.

---

## Phase 7 — Frontend / Mobile

**Relative effort:** Large (web) + medium (mobile, after web). Split into two sequential sub-phases; mobile does not start until web is done.

### Goal
A usable web application for the whole product, then a mobile app that reuses the same API — in Arabic (default) and English, dark/light themes.

### 7A — Web first (Angular)

#### Deliverables
- Angular (latest stable) application: TypeScript, standalone components, Signals, RxJS, lazy loading, Angular Material, dark/light themes.
- Screens, in priority order: authentication (login, token refresh handling), organization/user/role administration, knowledge upload and management (including file versioning display), Knowledge Assistant Q&A with citations and report view, agent execution list and detail (status, current agent, steps, timestamps, token usage, cost estimate, error details), approval inbox (approve / reject / request-modification, 24h expiry visible), workflow list/detail and execution history, audit log view.
- Language switching: Arabic (default) and English, per-organization default + per-user override; full UI translation for shipped screens (no mixed-language screens left as "later").
- Real-time updates via SignalR where they matter: execution progress, approval requests, completion notifications.
- Frontend tests: component/unit tests for shipped screens, E2E for the first-use-case flow (login → upload → ask → cited answer → report) and the approval flow.

#### Exit criteria / Definition of done (7A)
- The first use case works end-to-end in the browser: upload a document, ask a question, receive a cited answer, view/export the report — in Arabic and in English.
- An approver can complete approve / reject / request-modification from the approval inbox, and sees the 24h expiry.
- An execution's progress, steps, token usage, and errors are visible live.
- No screen calls an undocumented or unversioned API; no screen depends on an endpoint that does not enforce server-side authorization.

#### EXPLICITLY NOT in 7A
- No mobile app, no Ionic, no Capacitor — that is 7B, after 7A is done.
- No new backend features invented to suit the UI; if the UI needs an endpoint that does not exist, that is a Phase 4/5/6 gap to fix there, not a shortcut in the frontend.

### 7B — Mobile after web (Ionic + Capacitor)

#### Deliverables
- Ionic + Capacitor mobile app reusing the same versioned API as the web app: authentication, Knowledge Assistant Q&A with citations, approval inbox (approve / reject / request-modification), execution status view.
- Mobile-appropriate scope only: the full administration and workflow-definition screens are web-first and are not required on mobile unless Mohamed later decides otherwise.
- Offline/error behaviour defined: what the app shows when the local server is unreachable (this is a local-Docker product; the mobile device must reach the host on the local network — the exact mechanism is a Phase 7B design decision, not assumed here).

#### Exit criteria / Definition of done (7B)
- The mobile app performs the Knowledge Assistant Q&A flow and the approval flow against the same API as web, with citations and expiry visible.
- No mobile-only backend endpoint exists; web and mobile share the same versioned API.

#### Dependencies (7A and 7B)
- 7A depends on Phases 3–6 APIs being complete and stable (identity, agents, RAG, workflows, approvals).
- 7B depends on 7A being done — mobile does not start until web is done.
- Language and theming decisions from Phase 1.

#### EXPLICITLY NOT in Phase 7 as a whole
- No public app-store release plan, no production hosting (Phase 8).
- No new agents, tools, or workflow capabilities — Phase 7 is presentation of what Phases 4–6 already do.

---

## Phase 8 — Production Readiness

**Relative effort:** Medium-large. This phase does not add product features; it proves the product is safe, fast enough, observable, and deployable — and fixes what the proof finds.

### Goal
NEXUS AI is ready to be sold and run for real customer organizations: security-reviewed, performance-tested, observable, documented, and deployable through CI/CD — on whatever hosting Mohamed chooses at that point (still an open question; local Docker remains the deployment target until he decides otherwise).

### Deliverables
- **Security review:** full review against the locked security rules — tenant-isolation tests re-run and extended, prompt-injection test suite (including malicious documents and tool outputs), authentication/authorization review (JWT rotation, RBAC, permission coverage), secrets audit (no secrets in code, prompts, logs, or stored artifacts), rate-limit and abuse verification, audit-log completeness check. Every finding is fixed or explicitly recorded as an accepted risk with Mohamed's approval — no silent open findings.
- **Performance testing:** load and latency baselines for the first use case (upload, embedding, retrieval, Q&A) and for agent executions, on Mohamed's device and on the intended hosting shape once known; Ollama latency/throughput measured per model (`qwen2.5-coder:7b`, `nomic-embed-text:latest`) with concurrency limits set from evidence; Redis/RabbitMQ/SQL Server/Qdrant sizing checked against measured load; slow paths fixed or documented with their measured numbers.
- **Observability:** OpenTelemetry traces, Serilog structured logs, and metrics dashboards/alerts covering: API latency and errors, agent execution status/duration/token usage/cost estimate, approval waits and expiries, queue depth (RabbitMQ), vector-store health, Ollama health and latency, per-organization usage. Alert thresholds are set from the measured baselines, not guessed.
- **CI/CD:** build, test (unit, integration, API, architecture, AI eval, security, E2E), and deployment pipeline; versioned releases; database migration strategy; rollback procedure proven by a rehearsed rollback.
- **Documentation:** operator runbook (install, start/stop, backup/restore, upgrade, troubleshooting), administrator guide (organizations, roles, approvals, retention policies), user guide in Arabic and English, API documentation for the versioned contracts, architecture documentation updated to match what was actually built (any deviation from Phase 1 recorded with its reason).
- **Deployment:** deployment procedure for the chosen hosting (domain/hosting timing is Mohamed's decision — see open questions); local Docker remains a supported deployment; production configuration separated from local development configuration; backup and restore proven by a rehearsed restore.

### Exit criteria / Definition of done
- Security review complete with zero unrecorded findings; tenant-isolation, injection, and auth test suites pass.
- Performance baselines documented with measured numbers; no load test fails against its agreed threshold without a recorded decision.
- Observability dashboards and alerts live and verified against a real failure (e.g. Ollama down, Qdrant down) — an alert fires and the runbook step resolves it.
- CI/CD runs the full test suite on every change; a release can be deployed and rolled back by following the written procedure.
- Documentation is complete in Arabic and English where users see it, and matches the shipped system.
- Mohamed approves the release for sale to the first customer organization.

### Dependencies
- Phases 2–7 complete; hosting/domain decision from Mohamed (timing is open — Phase 8 cannot finish deployment work for a hosting shape that has not been chosen).
- Billing/pricing model decided (open question) if the first sale needs it — Phase 8 can complete the technical readiness without it, but the product cannot be sold until it is decided.

### EXPLICITLY NOT in this phase
- No new agents, tools, workflows, or frontend features — feature work stops; this phase proves and hardens what exists.
- No second customer onboarding work, no marketing, no sales material.
- No migration off Ollama/local models — the local-LLM decision stands unless Mohamed later decides otherwise.

---

## Sequencing summary

| Phase | Depends on | Relative effort |
|---|---|---|
| 1 Architecture / Planning | — (Mohamed's approval to proceed) | Docs only, in progress |
| 2 Infrastructure / Foundation | 1 approved | Medium |
| 3 Identity / Multi-Tenancy | 2 | Medium-large |
| 4 Agent Engine | 3 (+ 2) | Large |
| 5 Memory / RAG | 4, 3 | Large |
| 6 Workflow Engine | 4, 3 | Medium-large |
| 7A Web frontend | 3–6 | Large |
| 7B Mobile | 7A done | Medium |
| 8 Production Readiness | 2–7 | Medium-large |

No phase starts its build work until the phase it depends on meets its exit criteria. Phase 1 ends with Mohamed's approval before any code.
