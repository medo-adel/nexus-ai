# NEXUS AI — Phases 3–8 Handover (one continuous run)

> **Status: BUILT, not yet verified as a running stack.**
> Phases 3–8 were built in one continuous run on 2026-11-29, after Mohamed confirmed the Docker Desktop fix worked and said to continue. The repo is `~/workspace/nexus-ai/` — **466 files** (source only; caches removed).
>
> **What was verified in this VM:** Python only — **149 pytest passed, ruff clean** (re-run by the coordinator, 2026-11-29). Frontend + mobile `ng build` passed. **.NET was NEVER compiled or tested here** (no .NET SDK), **Docker was NEVER run here** (no Docker), **live Ollama/Qdrant/RabbitMQ were NEVER exercised here**. Every .NET/Docker claim in this document is therefore UNVERIFIED until the device steps in §3 pass.
>
> **Per-phase detail lives in:** `docs/handover/phase3.md`, `phase4.md`, `phase5.md`, `phase6.md`, `phase7.md`, `phase8.md`. This document is the consolidated summary — it does not replace them.
>
> **How to read the status:** a phase is "built" when its code exists per its plan; a phase is "done" only when its device verification (§3) passes on Mohamed's Windows device. **No phase 3–8 is "done" yet.**
>
> **Fix 2026-11-29 (after Mohamed's first `dotnet restore` on the full project):** restore failed with NU1102 — `Microsoft.AspNetCore.Identity` version 10.0.0 does not exist on NuGet (latest is 2.3.14) and NU1510 says it is already in the shared framework. Fixed by removing that PackageReference from `Nexus.Infrastructure.csproj` (`PasswordHasher<T>` comes from the `Microsoft.AspNetCore.App` FrameworkReference already present). Also fixed NU1603: `OpenTelemetry.Instrumentation.AspNetCore` has no 1.11.2 release (1.11.0, 1.11.1, then 1.12.0), so all three OTel packages are now pinned to 1.12.0. Remaining NU1902/NU1903 warnings (OpenTelemetry.Api 1.12.0 GHSA-g94r-2vxg-569j, fixed only in 1.15.3; System.Security.Cryptography.Pkcs 9.0.4) are warnings, not errors — recorded here, not silently fixed by a major version jump. Neither fix was build-verified in this VM (no .NET SDK); re-run `dotnet restore` on Mohamed's device to confirm.

## 1. What was built, per phase

### Phase 3 — Identity / Multi-Tenancy (built; device verification pending)
- **Domain:** `Organization`, `User`, `OrganizationMembership`, `Role`, `Permission`, `RolePermission`, `UserRole`, `RefreshToken`, `PasswordResetToken`, `AuditLog` + `AuditableEntity`, `PermissionCatalog` (Owner `*`, Admin all except `organizations.delete`, Member, Viewer).
- **Backend:** `NexusDbContext` with fail-closed global query filters (`OrganizationId` + `IsDeleted`); JWT (15-min access tokens, HMAC-SHA256) + refresh-token rotation (SHA-256 hashed, max 30 days, reuse revokes the whole family); Identity password hasher; `ICurrentTenant` from JWT claims; RBAC + one authorization policy per permission code; `TenantMiddleware` (path org ≠ JWT org → 403, never 404); rate limiting (login 5/min/IP, 120/min/user, 1000/min/org, 429 + `Retry-After`); audit-log writer; language resolver (header → user → org default → `ar`); runtime permission seeding (deterministic GUIDs); hand-written migration `20261129_InitialIdentity` + snapshot.
- **API:** `AuthController` (login/refresh/logout/logout-all/change-password/forgot/reset-password/me), `OrganizationsController`, `UsersController`, `RolesController` — per contracts §§4–5.
- **Tests claimed:** 63 `[Fact]` total (15 Phase 2 + 48 new). Every test file starts with `using Xunit;`.
- **Windows usability:** `infrastructure/scripts/dev-up.ps1`, `dev-down.ps1`, `seed-ollama.ps1` (exact mirrors of the `.sh` files — `.sh` does not run in PowerShell); runbook gained a PowerShell section. `.env.example` gained `NEXUS_JWT_SECRET` (placeholder, MUST CHANGE).
- **Not in this phase (correctly):** no agents, RAG, workflows, billing logic, two-approver rule, social login.

### Phase 4 — Agent Engine (built; device verification pending)
- **AI service:** ONE stateful LangGraph with 9 agent nodes (Supervisor → Planning → Research → Developer → Database → Testing → Reviewer → Documentation → Analyst), typed Pydantic state, `AsyncSqliteSaver` checkpoints, shared agent node (approval gate → LLM call → Pydantic output validation → token-budget enforcement → validated tool calls). Tools: DuckDuckGo web search (honest `available:false` when unreachable — sandbox TLS blocked it), SMTP email gated on approval, read-only allow-listed DB templates (raw SQL rejected). Injection/validation security modules; RabbitMQ publisher/consumer; eval harness (routing / tool selection / hallucination / output validation / failure recovery) with mocked LLM. Routes: `POST /executions`, `GET /executions/{id}`, `POST .../cancel`, `POST .../resume-approval`.
- **Approval interrupt:** approve → resume, reject → `approval_rejected`, request-modification → regenerate once (second → reject), 24h expiry = defined outcome (Cancel per definition default), full audit, no bypass.
- **Backend:** `Agent`/`AgentConfig` (versioned, one active), `Tool`/`ToolPermission`/`OrganizationToolSetting`, `Execution`/`ExecutionStep`, `Approval`/`ApprovalHistory`, `OutboxMessage`; migration `20261129_Phase4AgentEngine`; `AgentsController`, `ToolsController`, `ExecutionsController`, `ApprovalsController`; `AiServiceClient`; outbox publisher + relay; event consumer/applier (idempotent, terminal-wins); SignalR hubs `/hubs/executions`, `/hubs/approvals`, `/hubs/notifications`; org creation seeds the 9 agents + configs + grants. **26 new .NET tests.**
- **Decisions:** ADR-010 (DuckDuckGo provider, SQLite checkpointer, outbox, backplane/dedup deferred).
- **General-model recommendation: STILL OPEN.** Mock-provider evals are 1.0 across the board (harness proven, not the model). Live numbers for `qwen2.5-coder:7b` vs `qwen2.5:14b-instruct` vs `qwen3:8b` must be measured on Mohamed's device before deciding. No switch hardcoded.
- **Not in this phase (correctly):** no RAG/long-term memory, no workflow definitions, no frontend, no two-approver rule.

### Phase 5 — Memory / RAG: Company Knowledge Assistant (built; device verification pending)
- **AI service:** `app/rag/` (chunking ~1000/~200, real PDF/DOCX/TXT/MD/CSV extraction, Ollama embeddings, Qdrant client with MANDATORY `organization_id` filter, retrieval + re-ranking, citation validation, extractive grounded answers, ingestion pipeline, report builder), `app/memory/` (conversation/working/long-term/retention). Research agent wired to retrieval; Documentation/Analyst to reports; internal `app/api/routes/knowledge.py`; ingestion consumer. Redis dedup for document events.
- **Backend:** `KnowledgeDocument`/`KnowledgeChunk`/`Memory`/`Conversation`/`ConversationMessage` entities + migration `20261129_Phase5MemoryRag`; `KnowledgeController` + `MemoryController` (contracts §§10–11); upload (multipart, 202, 413/415 from the handler, idempotency, same filename → new version); ask (202 with executionId + conversationId, 422 with no indexed docs, 404 for foreign documentId); delete (409 if a running execution references the doc; deletes Qdrant points + SQL rows + bytes); `LocalFileStorage` (shared `knowledge-data` volume); `DocumentEventConsumer/Applier` (completed → Ready + chunk rows + superseded-version points deleted; failed → Failed + error code; idempotent, org-scoped). **28 new .NET tests.**
- **RAG evals (seeded Arabic + English handbook fixtures, mocked providers):** retrieval precision 1.00 / recall 1.00; unanswerable honesty 1.00 (4 questions); same question in Arabic and English returns grounded cited answers in the question's language; Org A query never retrieves Org B chunks.
- **Decisions:** ADR-011 (Qdrant collection schema, cosine distance, configurable vector size — default 768, **expected not verified** against the running `nomic-embed-text:latest`).
- **Not in this phase (correctly):** no workflows, no frontend screens, no OCR, no cross-org knowledge.

### Phase 6 — Workflow Engine (built; device verification pending)
- **AI service:** `app/graph/workflow.py` (definition model, validation, topological order, `{{input.*}}`/`{{step-<id>.output}}` templates, conditions) + `workflow_builder.py` (graph built from the definition: one generate+tools node pair per step, sequential/parallel/conditional routing, skip cascades, per-step timeouts/retries, approval gate before the step). **Fixed two real Phase 4 bugs:** duplicate LLM call on resume (generate/tools node split — LLM called exactly once across approve+resume, email sent once) and checkpoint serde warnings (strict `JsonPlusSerializer` allowlist, 0 warnings). Two-approver interrupts (distinct user IDs; same user twice refused; first approval stays `waiting_approval`); approval expiry (Cancel/Pause per definition, never auto-approve); idempotent side effects (retried email replays instead of re-sending); checkpoint-resume retry (rewinds to the checkpoint before the failing node); cancellation (clean termination, recorded status); resume-after-restart (second runner rehydrates run + pending interrupt — this exposed and fixed a real rehydration bug). Eval suite: routing 1.00, retry-without-duplication 1.00 (emails sent = 1), two-approver 1.00.
- **Backend:** `WorkflowDefinition` (versioned — PUT creates a new version row with a new id), `Workflow` (instance; `schedule_cron` stored field only, no scheduler), `Task` entities + migration `20261129_Phase6WorkflowEngine`; `WorkflowsController` + `TasksController`; `Approval` extended (`RequiredApprovals` 1..2, `ApprovalsReceived`, `ApprovalKind`); retry is now checkpoint-resume (ADR-012, supersedes Phase 4 from-start retry, with a guarded from-start fallback); expiry follows the definition's `on_approval_expired`; `IAiServiceClient` gained `RetryFromCheckpointAsync` + `ExpireApprovalAsync`. **45 new .NET tests.**
- **Real fix:** the `AiServiceUrl` Docker binding was CONFIRMED BROKEN (DI read only `Nexus:AiServiceUrl` from appsettings `localhost:8000`; Docker's flat `NEXUS_AI_SERVICE_URL` was ignored, and `localhost:8000` inside the api container points at itself). DI now reads the flat env var first; compose api-service default is now `http://ai-service:8000`.
- **Not in this phase (correctly):** no frontend workflow builder, no new agents/tools, no billing logic.

### Phase 7 — Frontend + Mobile (built; device verification pending, test suites never executed)
- **7A Web (Angular 20.2.4 + Material 20.2.14 + SignalR 9.0.19):** typed versioned `ApiClient` (`/api/v1`, correlation ID, error envelope, idempotency keys); auth service + 401→refresh-once→retry interceptor (single-flight; refresh failure → logout); JWT-derived permissions/roles/org/language; auth + permission guards; JSON-dictionary i18n (Arabic default, RTL, per-user override) — **349 keys each in ar/en, 0 missing either way**; dark/light themes; SignalR service (Execution/Approval/Notification hubs, auto-reconnect). 11 lazy features: auth/login, dashboard, organizations (settings/users/invite/roles), agents, workflows, executions (live steps, pause/resume/cancel/retry), knowledge (upload 50MB/type validation + versions/chunks, Q&A with citations + report, conversations), approvals (expiry countdown, approve/reject/request-modification, two-approver received-vs-required, per-approval audit), tasks, monitoring, settings. Every screen has loading/error/empty states.
- **7B Mobile (Ionic 8.8.21 + Capacitor 8.6.3):** scope only — login, Knowledge Q&A + citations, approval inbox, execution status; same `/api/v1`, no mobile-only endpoints; core/feature code copied from web, each file marked `COPIED from frontend/...` (no shared library in Phase 7). LAN mechanism documented: same Wi-Fi, `src/assets/app-config.json` → host LAN IP + port 5000, firewall rule for TCP 5000, verify via phone browser on `http://<LAN-IP>:5000/health`; offline = honest network error, no cached data.
- **Verification here:** `npm install` + `ng build` PASSED for both web (bundle 558.50 kB) and mobile. Karma specs (4 files) + Playwright E2E (first-use-case + approval flows, mocked API) are written but **NEVER EXECUTED** — no Chrome in this VM and the `npx playwright install chromium` approval timed out unanswered. Do not treat any frontend test suite as passed.
- **Gap found (not worked around):** no Monitoring/Billing controller existed (contracts §§14–15) — dashboard derived counts from list endpoints (first 100 rows only) and the audit log was shown as *unavailable*, never faked. Fixed in Phase 8 (see below).

### Phase 8 — Production Readiness (built; device verification pending)
- **Monitoring gap-fill:** `MonitoringController` (6 endpoints, all `monitoring.read`) + queries/DTOs; Billing (§15) deliberately NOT implemented (pricing undecided).
- **Audit completeness:** audit rows added/aligned for agent/tool/knowledge/approval-expiry/terminal-execution events (fixed action-name set per contract §14.2). **SignalR:** `Hubs.cs` now emits both `document.status_changed` and the contract names `document.ingestion_completed/failed`.
- **Security review (docs/security/phase8-security-review.md):** 10 findings FIXED (Monitoring gap, audit gaps, audit-name drift, SignalR names, no security headers — `SecurityHeadersMiddleware` added, untested rate limit, missing retention purge, no production frontend server — nginx + CSP added). 5 ACCEPTED RISKS needing Mohamed's approval (see §4). Key structural finding, proven by test: tool-result content never flows back to the LLM (executor returns only count summaries); the sanitizer is the second layer, not the first. Endpoint→permission→test coverage table: **73 endpoints, 0 UNKNOWN**; 12 bare-`[Authorize]` endpoints documented with reasons.
- **Retention purge:** `RetentionPurge` + `RetentionPurgeService` (disabled + dry-run by default; wired in `Program.cs`).
- **Performance baselines (docs/performance/baselines.md):** stubbed numbers only, labelled as such (chunking ~0.1 ms/doc, retrieval 0.1–0.3 ms, 6-step graph 0.06–0.07 s with stub LLM). Real Ollama numbers are a device procedure (§3) — no thresholds guessed.
- **Observability:** `docs/observability/dashboards-alerts.md` (6 dashboards, 13 alerts, induced-failure drill). **CI/CD:** `.github/workflows/ci.yml` (python / dotnet / migration-drift check / frontend / mobile / tag-triggered release). **Deployment:** `docker-compose.prod.yml`, production nginx frontend image, `appsettings.Production.json`, prod-vs-dev config separation documented. **Backup:** `backup-local.sh` + `backup-local.ps1` (SQL Server + Qdrant snapshot) + restore rehearsal checklist in `docs/runbooks/operations.md`.
- **Docs:** operator runbook (`docs/runbooks/operations.md`), administrator guide, user guides in Arabic AND English, API reference (`docs/api/03-api-reference.md`), as-built architecture (`docs/architecture/04-as-built.md`).
- **Tests claimed:** Python 149 passed here (141 + 5 injection + 3 perf — re-run by the coordinator: **149 passed, 1 warning, ruff clean**). .NET: 28 new tests (190 `[Fact]` total across the repo — matches 63+26+28+45+28). .NET tests, Docker stack, live backup/restore, live rollback, live alerts, CI runs, production image build, `.ps1` execution, Karma/Playwright — all NEVER ran here.

## 2. What was VERIFIED here (coordinator re-check, 2026-11-29)

| Check | Command / method | Result |
|---|---|---|
| Python tests | `cd ai-service && /tmp/nexus-venv/bin/python -m pytest -q` | **149 passed, 1 warning** (pre-existing Starlette TestClient DeprecationWarning) |
| Python lint | `ruff check app tests` | **All checks passed** |
| Frontend build | `npm install` + `npx ng build` (Phase 7 worker) | Passed; bundle 558.50 kB (58.50 kB over the 500 kB budget — recorded, not hidden) |
| Mobile build | `npm install` + `npx ng build` (Phase 7 worker) | Passed |
| .NET static | `.csproj` XML parse (9 files), `.cs` brace/paren balance (173 files), `using Xunit;` present in every test file that uses `[Fact]` (TestDb.cs is a helper with 0 `[Fact]` — correctly exempt) | All OK |
| Config validity | YAML parse (docker-compose.yml, docker-compose.prod.yml, override, ci.yml), JSON parse (21 files incl. appsettings + Production) | All OK |
| Secret scan | grep whole repo for hardcoded passwords/keys/secrets | Clean — only test-fixture passwords (`Owner1234`, `Member1234`, `WrongPass9`, `hunter2`) and `<redacted>` placeholders; no real `.env`, `.pem`, `.key` |
| Test counts | `grep -r [Fact] backend/tests` | **190 `[Fact]`** — exactly 63+26+28+45+28 as claimed per phase |
| File tree | `find` vs Phase 1 folder-structure §5 | Matches per-phase rows (plus Phase 8 additions recorded as deviations) |
| Repo hygiene | `__pycache__` / `.pytest_cache` / `.ruff_cache` / `node_modules` / `dist` / `www` | Removed; repo is source-only (466 files) |

**NOT verified here, by definition of this VM:** `dotnet restore/build/test`, `dotnet ef` (migrations + snapshot consistency), `docker compose up`, live SQL Server/Redis/RabbitMQ/Qdrant/Ollama, live LLM generation/embeddings, Karma/Playwright test execution, `.ps1` script execution, CI runs, production image build, live backup/restore/rollback, live alert firing. The hand-written EF Core migrations + model snapshot are the highest-risk unverified artefacts — the device `migrations add __DeviceCheck` step (§3) exists specifically to catch drift.

## 3. What MUST be verified on Mohamed's device (in order)

Run from PowerShell, from the repo root unless stated. Stop at the first failure and send the error back — do not skip ahead.

```powershell
# 0. Prerequisites: Docker Desktop Running, .NET 10 SDK, Python 3.12, Node 24.
#    Copy the repo to the device first (it is not on the device yet beyond Phase 2).

# 1. .NET build + tests (expect 190 tests passing)
cd backend
dotnet restore
dotnet build Nexus.sln -c Release
dotnet test Nexus.sln -c Release

# 2. Migration drift check (expect NO drift — empty migration)
dotnet tool install --global dotnet-ef --version 10.0.0
dotnet ef migrations add __DeviceCheck --project src/Nexus.Infrastructure --startup-project src/Nexus.Api
# expect: no model changes reported; then remove it:
dotnet ef migrations remove --project src/Nexus.Infrastructure --startup-project src/Nexus.Api
dotnet ef database update --project src/Nexus.Infrastructure --startup-project src/Nexus.Api

# 3. Full stack up + health
cd ..
.\infrastructure\scripts\dev-up.ps1
docker compose ps
curl.exe -i http://localhost:5000/health
curl.exe -i http://localhost:5000/ready
curl.exe -i http://localhost:8000/health
curl.exe -i http://localhost:8000/ready
curl.exe http://localhost:6333/healthz
curl.exe http://localhost:11434/api/tags
docker compose exec redis redis-cli ping        # expect PONG

# 4. Ollama models + vector size (do this BEFORE any RAG test)
.\infrastructure\scripts\seed-ollama.ps1
docker compose exec ollama ollama list          # expect nomic-embed-text:latest + qwen2.5-coder:7b
curl.exe -X POST http://localhost:11434/api/embed -H "Content-Type: application/json" -d '{"model":"nomic-embed-text:latest","input":"test"}'
# expect embedding length 768; if it is NOT 768, set NEXUS_QDRANT_VECTOR_SIZE to the real value and rebuild the Qdrant collection

# 5. Python service tests on the device
cd ai-service
python -m venv .venv; .venv\Scripts\Activate.ps1; pip install -e .[dev]
python -m pytest -q                              # expect 149 passed
python -m ruff check app tests

# 6. Frontend + mobile
cd ..\frontend
npm ci; npm run build; npm test
npx playwright install chromium; npm run test:e2e
npm start                                        # http://localhost:4200
cd ..\mobile
npm ci; npm run build

# 7. First-use-case end-to-end (in the browser, Arabic AND English)
#    Register an org -> login -> upload the Arabic handbook -> wait for Ready
#    -> ask in Arabic -> cited answer (21 days) -> ask in English -> cited answer
#    -> view report -> conversation history. Then: unanswerable question (Wi-Fi
#    password) -> honest "not in the documents". Leakage: second org must never
#    see the first org's answers. Versioning: re-upload with 10 days -> answer 10, never 21.

# 8. Approval flow (browser + API)
#    Workflow with an approval step: execute -> waiting_approval -> approve -> completes.
#    Reject path, request-modification path, two-approver financial step (1 approval
#    insufficient; same user twice -> 409; second distinct approver completes; audit shows both).
#    Expiry: an approval left 24h (or forced via the sweeper) follows the definition's
#    on_approval_expired outcome and never hangs or auto-approves.

# 9. Workflow proofs (API)
#    Defined workflow end-to-end; resume-after-restart (restart only ai-service mid-run,
#    approve, steps 1-2 must NOT re-run); retry-without-duplication (email sent exactly
#    once, audit shows retryFrom: "checkpoint"); cancellation (cancelled + timestamps, retry -> 409).

# 10. Production readiness rehearsal
.\infrastructure\scripts\backup-local.ps1
# Restore rehearsal per docs/runbooks/operations.md §4.
# Perf measurement per docs/performance/baselines.md §2 (Ollama TTFT + tokens/sec,
# embedding throughput, 2-3 concurrent requests).
# Alert drill per docs/observability/dashboards-alerts.md (stop ollama/qdrant/redis,
# watch /ready degrade and recover).
# Production compose: docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d --build
```

**Only after §3 steps 1–9 pass is the product verified as a running system. Until then, everything in §1 is "built, not proven on the device".**

## 4. Deviations from Phase 1 (consolidated — full detail in per-phase handovers)

| # | Deviation | Reason |
|---|---|---|
| D1 | PascalCase DB naming (vs ERD snake_case) | Phase 3: EF Core convention; entities doc is the field source of truth |
| D2 | Org DELETE is soft-delete (vs API contract §5.5 destructive) | Matches entities doc §4 retention; hard delete is the Phase 8 purge job |
| D3 | `PasswordResetToken` table added; login accepts optional `organizationId`; password policy decided (min 8, ≥1 letter + ≥1 digit); invite expiry 7 days | Phase 3: contract gaps decided explicitly, recorded in phase3.md |
| D4 | `defaultAgentModel` accepted but not persisted; idempotency replay returns fresh tokens; runtime (not HasData) permission seeding; hand-written migrations/snapshots | Phase 3: pragmatic, recorded |
| D5 | `/ready` status word differs between services (`.NET`: `unhealthy`; Python: `degraded` for the same 503) | Phase 2/3: HTTP mapping identical; vocabulary alignment still open |
| D6 | Viewer lacks `users.read` (contract §5.8 says Viewer may read own record) | Phase 3: recorded; own-record read is enforced in code, not via the permission |
| D7 | `ExecutionStep.StepKey` (AI step id) + nullable `Approval.RequestedByUserId` ("system" requester); approval-expiry default outcome is Cancel; retry was from-start in Phase 4 | Phase 4: additive fields; retry superseded in Phase 6 (ADR-012) |
| D8 | No SignalR Redis backplane; event dedup in-memory for execution events (Redis dedup only for document events, Phase 5) | Single-instance local product; recorded as accepted risk |
| D9 | Web Search provider = DuckDuckGo (ADR-010); live search unverified (sandbox TLS blocked it; provider honestly returns `available:false`) | No provider key exists; honest-unavailable beats invented results |
| D10 | Checkpointer = SQLite (`AsyncSqliteSaver`) | Phase 4: durable enough for local single-instance; recorded (ADR-010) |
| D11 | Upload 202 `id` is the new version row's id (vs contract §10.3 "same id" wording); `KnowledgeDocument.ErrorCode` added; size/type checks in the handler not the validator | Phase 5: row model kept per entities doc; recorded in phase5.md + ADR-011 |
| D12 | `AiServiceUrl` binding was genuinely broken in Docker and was FIXED (DI now reads flat env var first; compose default `http://ai-service:8000`) | Phase 6: real bug, not a design choice |
| D13 | Workflow `is_active` bit → `Status` draft\|active\|archived; versions are rows (PUT returns a NEW id — clients must use the returned id); Workflow instances: entity+migration only, no controller | Phase 6: recorded in phase6.md |
| D14 | Retry is checkpoint-resume (supersedes Phase 4 from-start) | Phase 6: ADR-012 |
| D15 | Definition casing: Pydantic models accept camelCase aliases (`populate_by_name=True`) — a .NET-sent definition would otherwise fail validation | Phase 6: caught in final verification, fixed + tested |
| D16 | i18n = JSON dictionaries (matches Phase 1 tree, no ADR); workflow authoring is a JSON form, not a visual builder; mobile sharing is a copy, not a library; `@angular/*` pinned `~20.2.0` (mixed `^20.0.0`/`^20.3.0` fails ERESOLVE); `tsconfig.app.json`/`tsconfig.spec.json` split | Phase 7: recorded in phase7.md |
| D17 | Monitoring controller added in Phase 8 (gap-fill for contracts §§14–15, which Phases 3–6 never implemented); Billing (§15) NOT implemented | Phase 8: contracted scope completed, not a new feature |
| D18 | `tool.configured` audit action is not in the contract §14.2 fixed set (contract amendment needed) | Phase 8: an audit gap was worse than a naming gap |
| D19 | `.NET` E2E test project `Nexus.E2E.Tests` (Phase 1 tree) was never created in any phase; frontend Playwright E2E exists instead | Phase 8: recorded, not invented |
| D20 | New Phase 8 dirs/files not in the Phase 1 tree: `.github/workflows/`, `docs/security|observability|performance|guides/`, `docker-compose.prod.yml`, `nginx.conf`, `frontend.prod.Dockerfile`, `backup-local.ps1` | Phase 8 deliverables by definition |
| D21 | `ruff format --check` fails on 40 pre-existing files (tree was never format-clean); CI gates `ruff check` only | Phase 8: recorded decision, not hidden |
| D22 | Startup log still says "Phase 5" (cosmetic); overview stats aggregate in memory (revisit server-side past ~10k executions/period); `AuditLog` has no `ActorType` column (derived in DTO) | Phase 8: recorded |

No deviation changes a locked Phase 1 decision (local Ollama, models, ports, service split, multi-tenancy model, approval model, first tools, first use case).

## 5. Known limitations + decisions still open for Mohamed

### Limitations designed around (not solved)
- **`qwen2.5-coder:7b` reasoning/Arabic limits (Risk 1, likelihood High):** code-specialised 7B model, weaker at general reasoning, multi-step planning, and Arabic. Designed around with: per-agent model swap by config, small steps + explicit structured output + validation of every agent output, Reviewer as quality gate, narrow tasks per agent, Arabic eval cases mandatory. **The model was never measured live here** — mock-provider evals are 1.0, which proves the harness, not the model. Live-model evals on Mohamed's device decide whether/when Supervisor/Planning/Research move to `qwen2.5:14b-instruct` or `qwen3:8b`.
- **Ollama hardware limits (Risk 2):** everything runs on Mohamed's device; no hardware specs were ever supplied, no latency/throughput measured. Concurrency limits and the hardware floor are TBD from the §3 step-10 measurement.
- **Answers are extractive in v1** (Phase 5): grounded answers quote retrieved chunks; no abstractive generation pass over them yet.
- **Pause/resume/retry are between-steps only** (Phase 4/6): a step in flight cannot be paused mid-LLM-call. Resuming a Pause-expired execution is NOT supported (cancel or start fresh).
- **AI internal API has no auth** (localhost only) — accepted risk, needs Mohamed's approval to keep.
- **No SignalR backplane; execution-event dedup is in-memory** — fine for single-instance local; must be revisited before any multi-instance deployment.
- **Qdrant image is `latest` (unpinned); `RabbitMQ.Client 7.1.2` + `pyodbc 5.2.0` unverified** (no live run here).
- **Qdrant vector size 768 is expected, not verified** — §3 step 4 is the check.
- **Tokens in `localStorage`** (frontend) — accepted risk pending Mohamed's approval, with compensating controls documented in the security review (15-min tokens, rotation + family revocation, API headers, nginx CSP, Angular escaping). Alternative (HttpOnly-cookie + CSRF rework) is a future commission, not done here.
- **Grounded answers may quote injected sentences as evidence** (with flags recorded) — design note in the security review, not a finding; Mohamed may decide to exclude them instead.
- **Frontend bundle 558.50 kB vs 500 kB budget** — over by 58.50 kB, recorded.

### Decisions still open (only Mohamed can make them)
1. **Billing/pricing model** — blocks selling the SaaS. Technical readiness can complete without it; the product cannot be sold until it is decided.
2. **Hosting/domain + TLS** — local Docker remains the deployment target; hosted deployment is a later decision.
3. **General LLM model** (`qwen2.5:14b-instruct` vs `qwen3:8b`) — decide from live-model eval numbers on Mohamed's device (procedure in phase4.md §5.8 + phase8.md §6).
4. **Hardware floor** — decided by the device baseline run (§3 step 10).
5. **Accepted risks in the security review (5)** — localStorage tokens; AI internal API without auth; no SignalR backplane / in-memory dedup; Qdrant `latest` unpinned; billing undecided. Each needs Mohamed's explicit approval to keep.
6. **Pin the Qdrant image version**; keep grounded answers quoting injected sentences as evidence, or exclude them.

### Files to read next (in order)
1. This handover (`docs/handover/phases3-8.md`) — the summary you are reading.
2. Per-phase handovers for the detail behind any claim above.
3. `docs/architecture/04-as-built.md` — what was actually built vs Phase 1.
4. `docs/security/phase8-security-review.md` + `docs/security/endpoint-permission-coverage.md` — the 10 fixed findings + 5 accepted risks.
5. `docs/runbooks/operations.md` — install, backup/restore rehearsal, rollback, troubleshooting.
6. `docs/performance/baselines.md` §2 — the device measurement procedure.
