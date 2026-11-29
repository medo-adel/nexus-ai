# Handover — Phase 8: Production Readiness

Date: 2026-11-29. Builder: Phase 8 subagent (parent orchestrator).
Status: **built and verified where this VM allows; the device steps
below are NOT done and must run on Mohamed's machine before the
product carries real data.**

Phase 8 adds no new product features. It proves the product is safe,
fast enough, observable and deployable — and fixes what the proof
found. One authorised gap-fill: the Monitoring endpoints (contract
§14), which Phases 3–6 never implemented.

## 1. What was built

### 1.1 Monitoring (gap-fill, contract §14)

- `backend/src/Nexus.Api/Controllers/V1/MonitoringController.cs`
  (NEW) — route `api/v1/organizations/{id}/monitoring`, all actions
  `[Authorize(Policy = monitoring.read)]`: `GET overview`,
  `GET audit-log`, `GET audit-log/{entryId}`, `GET executions/stats`,
  `GET agents/stats`, `GET health` (§14.5, reuses the `/ready` probes).
- `backend/src/Nexus.Application/Monitoring/DTOs/MonitoringDtos.cs`,
  `Queries/MonitoringQueries.cs` (NEW). Overview defaults to the
  current calendar month; cost is `0 USD / local-compute`; TimedOut
  counts under Failed; modification-requested approvals count under
  Pending. Audit list supports §14.2 filters (actorId, action,
  resourceType, resourceId, from/to) + default `createdAt:desc`.
- Billing (§15) deliberately NOT implemented — pricing undecided,
  nothing invented.

### 1.2 Audit completeness (fixes to existing code)

- Agent create/update/delete now write `agent.created/updated/deleted`;
  tool configure writes `tool.configured` (**not** in the §14.2 fixed
  action set — the contract lists no tool action; amendment needed,
  see §6).
- Renamed to the §14.2 fixed set: `approval.approved/rejected/
  modification_requested` (was `approval.decided`),
  `knowledge.document.uploaded/deleted` (was `document.uploaded/
  deleted`). RabbitMQ event names unchanged.
- Approval expiry now audited in both paths (decide handler's
  eager-expiry branch + `ApprovalExpiryService` sweeper).
- `ExecutionEventApplier` now audits `execution.completed/failed/
  cancelled` (TimedOut → `failed` + `reason: timed_out`) and
  `approval.requested`; guarded against duplicates (early return on
  already-terminal / already-decided).

### 1.3 SignalR alignment

- `RealtimeNotifier.DocumentStatusChangedAsync` now emits BOTH
  `document.status_changed` (kept — the frontend relies on it) and
  the contract names `document.ingestion_completed` /
  `document.ingestion_failed`. Frontend + mobile clients subscribe
  to all three; the stale "DEVIATION" comment in both
  `signalr.service.ts` copies is updated.

### 1.4 Retention purge (entities §4 — was "not yet built")

- `backend/src/Nexus.Infrastructure/Retention/RetentionPurge.cs` +
  `RetentionPurgeService.cs` (NEW), wired in `DependencyInjection.cs`
  + `Program.cs`, config in `appsettings.json` (`Nexus:Retention`:
  `Enabled: false, DryRun: true, IntervalHours: 24`).
- Implements the §4 table: refresh tokens, memberships (1 y),
  user anonymisation (30 d, never hard-deleted while audit rows
  reference them), tasks/executions/approvals (2 y), knowledge
  versions (90 d) + soft-deleted docs (30 d, Qdrant points deleted
  FIRST), memories (expiry), audit logs (2 y), orgs (90 d, children
  first). Writes one `retention.purge` summary audit row per run.
- Known limits: memory Qdrant points are NOT deleted (no AI-service
  endpoint — counted + warning-logged); execution-step output is NOT
  truncated (32,768-char limit chosen but not applied — truncating
  mid-JSON would corrupt stored output); outbox messages have no
  retention rule in §4.

### 1.5 Frontend monitoring wiring

- `frontend/src/app/features/monitoring/monitoring.service.ts` (NEW)
  + models in `core/http/models.ts` (`MonitoringOverview`,
  `MonitoringAuditLogEntry`).
- `monitoring.component.ts` rewritten: real §14 overview + audit log
  + authenticated health; the "audit log unavailable" card is now
  only a fallback if the call fails (old backend). i18n: 1 new key
  (`monitoring.auditLogEmpty`) in ar + en — **349 keys each, key sets
  identical** (was 348).
- `auth.service.ts` comment (web + mobile) records the Phase 8
  token-storage decision (see §3).

### 1.6 Security

- `backend/src/Nexus.Api/Middleware/SecurityHeadersMiddleware.cs`
  (NEW, registered FIRST in `Program.cs`): CSP
  `default-src 'none'; frame-ancestors 'none'` + nosniff / DENY /
  no-referrer on every API response.
- Production nginx CSP for the SPA (`infrastructure/docker/nginx.conf`).
- Secret scan re-run 2026-11-29: **clean** (only test-fixture
  passwords + `<redacted>` placeholders; no real `.env`).
- Rate-limit test added (`RateLimitTests`): 4th login in a minute →
  429 + `Retry-After: 60` + `rate_limited`; `/health` never limited.
- Endpoint → permission → test coverage:
  `infrastructure/scripts/phase8-endpoint-coverage.py` now also
  writes `docs/security/endpoint-permission-coverage.md`.
  **73 endpoints, 12 bare-`[Authorize]` (documented reasons),
  0 without a test reference** (was 29 UNKNOWN before Phase 8).

### 1.7 Python: injection suite + performance baselines

- `ai-service/tests/unit/test_injection.py` (+5 tests): malicious
  tool-output text flagged/delimited/redacted (EN + AR + secret);
  benign output not flagged; malicious search snippet **never
  reaches the LLM** (structural: the executor returns only a count
  summary — see §3); grounded answer flags a malicious chunk.
- `ai-service/tests/unit/test_performance_baseline.py` (NEW, 3 tests):
  chunking, retrieval (stubbed embeddings), full graph run (stub
  LLM) — all numbers labelled STUBBED.
- `app/security/injection.py` + `tests/unit/test_injection.py` were
  `ruff format`-formatted (cosmetic line-splitting only, regex
  strings untouched). Note: `ruff format --check` still fails on
  40 pre-existing files — the tree was never format-clean; CI gates
  `ruff check` only (see §2).

### 1.8 CI/CD

- `.github/workflows/ci.yml` (NEW, GitHub Actions — the default; no
  CI host existed): jobs `python` (pytest + ruff), `dotnet`
  (build + all 5 test projects, .NET 10 SDK), `migration-check`
  (scratch migration fails on model drift; EF CLI pinned to 10.0.0),
  `frontend` (npm ci, ng build, Karma ChromeHeadless, Playwright
  install as an explicit step + E2E), `mobile` (npm ci, ng build),
  `release` (tag `v*` → GitHub release with compose files + env
  example + operator runbook). **CI has never run** (no repo host
  configured in this VM) — first push will prove it.

### 1.9 Backup

- `infrastructure/scripts/backup-local.sh` (NEW) +
  `backup-local.ps1` (NEW): SQL Server `.bak` + Qdrant snapshots
  (`knowledge_chunks`, `memories`) + knowledge-files tarball.
  `backups/` added to `.gitignore`. The `.sh` passes `bash -n`;
  the `.ps1` was **not executed** (no PowerShell in this VM) —
  device step §5.
- Restore procedure + rehearsal checklist in
  `docs/runbooks/operations.md` §4. **Not rehearsed live.**

### 1.10 Deployment (production)

- `docker-compose.prod.yml` (NEW): prod overrides only — frontend
  becomes the nginx image, `ASPNETCORE_ENVIRONMENT` /
  `NEXUS_ENVIRONMENT` become `Production`. Passing `-f` means the
  dev override file is not loaded (intentional).
- `infrastructure/docker/frontend.prod.Dockerfile` (NEW, multi-stage
  node → nginx, fails loudly if Angular's output layout changes) +
  `infrastructure/docker/nginx.conf` (NEW: SPA fallback, hashed-asset
  caching, CSP).
- `backend/src/Nexus.Api/appsettings.Production.json` (NEW:
  Production environment marker, Serilog Information).
- **Never built or run here** (no Docker) — device step §5.

### 1.11 Observability

- `docs/observability/dashboards-alerts.md` (NEW): 6 dashboard
  definitions (D1–D6), 13 alerts (A1–A13) with signal source,
  threshold status (TBD from baselines — never guessed), severity
  and runbook step; induced-failure drill (device, §5).
- Reality check: no metrics pipeline exists (Serilog console only,
  OTel console exporter only). The doc defines what to watch and
  where to see it today; the metrics-pipeline follow-up is specified
  for later, not built now.

### 1.12 Documentation (all NEW unless noted)

- `docs/runbooks/operations.md` — install, start/stop, daily health
  check, backup/restore (+ rehearsal checklist), prod vs dev config,
  upgrade, migration strategy, rollback (+ checklist),
  troubleshooting table, retention-purge operator notes.
- `docs/guides/administrator-guide.md` — orgs, roles (Owner/Admin/
  Member/Viewer + the `monitoring.read` split), approvals incl.
  two-approver distinctness, retention, monitoring, security notes.
- `docs/guides/user-guide-ar.md`, `user-guide-en.md` — first use
  case end-to-end + approvals + FAQ.
- `docs/api/03-api-reference.md` — implemented API, with the
  Differences-from-contract section (7 items).
- `docs/architecture/04-as-built.md` — Phase 4 (13) + Phase 5 (8) +
  Phase 6 (10) + Phase 7 (8) + Phase 8 (10) deviations, with reasons;
  Phase 1 docs untouched.
- `docs/security/phase8-security-review.md` — coverage, secret scan,
  10 FIXED findings, 5 accepted risks, injection evidence, tenant
  isolation evidence, auth review, all-8-risks re-verification.
- `docs/performance/baselines.md` — stubbed results, device
  procedure (PowerShell), results template, sizing check.
- `docs/security/endpoint-permission-coverage.md` — generated table
  (73 endpoints).

## 2. What was verified HERE (exact commands + results)

| Check | Command | Result |
|---|---|---|
| Python full suite | `/tmp/nexus-venv/bin/python -m pytest tests/` (in `ai-service/`) | **149 passed**, 1 warning (Starlette deprecation, pre-existing) in 10.31 s. Was 141 → +8 new (5 injection, 3 perf) |
| Python lint | `ruff check app tests` | All checks passed |
| Python perf numbers | `pytest tests/unit/test_performance_baseline.py -s -q` | chunking ~0.1 ms per ~500-char doc; retrieval 0.1–0.3 ms (stubbed); graph 6 steps in 0.06–0.07 s (stub LLM). Full numbers in `docs/performance/baselines.md` |
| Frontend build | `npm ci` then `npx ng build` (Node 24.22.1, npm 10.9.4) | **Passed** (927 packages). Warnings (pre-existing): NG8107 optional-chain warnings in `workflows.component.ts` etc.; bundle budget exceeded by 58.50 kB (558.50 kB vs 500 kB). Output `dist/nexus-portal`. node_modules + dist removed afterwards; package-lock.json kept |
| Mobile build | `npm ci` then `npx ng build` | **Passed** (988 packages). Same NG8107 warnings. Output `www`. node_modules + www removed afterwards; package-lock.json kept |
| YAML validity | `yaml.safe_load` on all 4 YAML files | All valid (incl. new `ci.yml`, `docker-compose.prod.yml`) |
| JSON validity | `json.load` on all 21 JSON files | All valid (incl. i18n ar/en, appsettings.*) |
| .csproj XML | `xml.dom.minidom.parse` on all 9 .csproj | All valid |
| .cs brace balance | scanner over all 173 .cs files | 0 unbalanced |
| Secret scan | repo-wide grep (see security review §2) | Clean |
| Endpoint coverage | `python3 infrastructure/scripts/phase8-endpoint-coverage.py` | 73 endpoints, 0 UNKNOWN; all 6 Monitoring endpoints `monitoring.read` + YES |
| i18n key sets | key-set comparison ar vs en | Identical; 349 keys each |
| Backup script syntax | `bash -n infrastructure/scripts/backup-local.sh` | OK |
| No innerHTML | grep `innerHTML\|bypassSecurityTrust\|DomSanitizer` in frontend + mobile | 0 matches (Angular default escaping is the XSS baseline) |

### NOT verified here (honest list)

- **.NET build/test** — no .NET SDK in this VM. New tests:
  `MonitoringTests` (6), `RetentionPurgeTests` (5),
  `MonitoringApiTests` (5), `PermissionCoverageTests` (8),
  `SecurityHeadersTests` (2), `RateLimitTests` (2). Claimed prior
  counts: .NET 162, Python 141 (now 149, verified).
- **Docker stack, live Ollama/Qdrant, live backup/restore,
  live alert firing, live rollback** — no Docker in this VM.
- **Frontend unit (Karma) / E2E (Playwright)** — written, never
  executed (no Chrome/browser in this VM; Playwright install
  approval timed out in Phase 7 — no new approval was requested
  from inside this run).
- **CI workflow** — never run (no repo host configured here).
- **Production Docker image** — never built (no Docker).
- **`.ps1` scripts** — read only, never executed (no PowerShell).

## 3. Decisions taken in Phase 8 (recorded, need Mohamed's approval where noted)

1. **Monitoring gap-fill implemented per contract §14** (not a new
   feature — completion of contracted scope).
2. **localStorage tokens = ACCEPTED RISK** (needs Mohamed's
   approval). Reasons: memory-only tokens force re-login on every
   reload while the 30-day refresh token would stay in localStorage
   anyway (marginal gain); the proper fix (HttpOnly cookies + CSRF)
   changes the v1 auth contract and is a multi-day cross-codebase
   change that cannot be verified here. Compensating controls:
   15-min access tokens, refresh rotation + family revocation,
   API security headers, production nginx CSP, Angular escaping.
   See security review R-A1.
3. **Tool-output content never flows back to the LLM** (structural
   defence, verified by test): the executor returns only count
   summaries; the sanitizer is the second layer.
4. **Grounded answers quote injected sentences as evidence** (by
   design — flagged chunks stay usable; the flag is the visibility).
   If Mohamed wants injected sentences excluded entirely, that is a
   product decision.
5. **Retention purge disabled + dry-run by default**; enabling it is
   a deliberate operator decision (backup first).
6. **Alert thresholds are TBD from device baselines** — none guessed.
7. **CI host = GitHub Actions** (default; no host existed).
8. **`ruff format` is NOT gated in CI** — 40 pre-existing files are
   not format-clean; gating it would require reformatting the whole
   tree (out of scope). `ruff check` is gated.

## 4. Open decisions for Mohamed (unchanged + Phase 8 additions)

- **Billing/pricing model** — UNDECIDED. The product cannot be sold
  until decided. No pricing invented.
- **Hosting/domain + TLS** — local Docker remains the target; no
  domain chosen. Do not expose port 4200 publicly without TLS.
- **General LLM model** (Supervisor/Planning/Research:
  `qwen2.5:14b-instruct` vs `qwen3:8b`) — decide by evaluation
  (procedure in §6 below).
- **Hardware floor** — decided by the device baseline run
  (`docs/performance/baselines.md` §2–3).
- **localStorage token risk (R-A1)** — accept, or commission the
  HttpOnly-cookie + CSRF rework (post-v1).
- **Qdrant image pin** — `latest` today; pin a version before a
  release (the restore rehearsal validates it).
- **Grounded-answer quoting** (§3.4) — keep as designed, or exclude
  injected sentences from answers.

## 5. MUST be verified on Mohamed's device (exact PowerShell)

Run from the repo root, Docker Desktop Running, stack up
(`dev-up.ps1`, `seed-ollama.ps1`).

```powershell
# --- .NET: build + ALL tests (incl. the 28 new Phase 8 tests) ---
cd backend
dotnet build Nexus.sln -c Release
dotnet test Nexus.sln -c Release
# Expected: all pass, incl. Nexus.Security.Tests (MonitoringApiTests,
# PermissionCoverageTests, SecurityHeadersTests, RateLimitTests) and
# Nexus.Infrastructure.Tests (MonitoringTests, RetentionPurgeTests).
# If anything fails, report the test name + message back — do not edit
# tests to make them pass.

# --- EF Core: model vs migrations agree ---
dotnet tool install --global dotnet-ef --version 10.0.0
dotnet ef migrations add __DeviceCheck --project src/Nexus.Infrastructure --startup-project src/Nexus.Api
git status --porcelain src/Nexus.Infrastructure/Migrations
# Expected: NO output (no drift). Then remove the scratch migration:
dotnet ef migrations remove --project src/Nexus.Infrastructure --startup-project src/Nexus.Api

# --- Frontend unit + E2E (first execution ever) ---
cd ..\frontend
npm ci
npm run build
$env:CHROME_BIN = "C:\Program Files\Google\Chrome\Application\chrome.exe"  # if Chrome is installed elsewhere, point here
npm test
npx playwright install chromium
npm run test:e2e
# Expected: unit + E2E green. If Karma cannot find Chrome, install it
# first (https://www.google.com/chrome/) and re-run.

# --- Mobile build ---
cd ..\mobile
npm ci
npm run build

# --- Production deployment (first build ever) ---
cd ..
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d --build
curl.exe http://localhost:5000/ready
# Expected: overall healthy. Open http://localhost:4200 — the app loads
# from nginx; check the browser devtools Network tab for the CSP header.

# --- Performance measurement (fills docs/performance/baselines.md §3) ---
# Follow docs/performance/baselines.md §2 (A–E) and paste the filled
# template back. This decides the hardware floor + alert thresholds.

# --- Backup + restore rehearsal (first time ever) ---
.\infrastructure\scripts\backup-local.ps1
# Then follow docs/runbooks/operations.md §4 (restore + checklist).
# Record the rehearsal time; that is the real recovery time.

# --- Alert drill (induced failure, ~15 min) ---
# Follow docs/observability/dashboards-alerts.md § "Induced-failure drill":
# stop ollama, watch /ready go degraded, start it, watch it recover;
# repeat for qdrant and redis. Record detect/recover times.
```

## 6. General-model decision — eval procedure (still open)

Do NOT decide `qwen2.5:14b-instruct` vs `qwen3:8b` from this phase.
Decide by evaluation on the device:

1. Pull both models: `ollama pull qwen2.5:14b-instruct`,
   `ollama pull qwen3:8b`.
2. Run the existing eval harnesses
   (`ai-service/tests/evals/` — routing, RAG retrieval, tool
   selection, hallucination) with each model as the generation
   model (set `NEXUS_MODEL_SUPERVISOR` / per-agent model overrides
   — see `ai-service/app/llm/models.py`).
3. Score: correctness on the eval suites, plus the device numbers
   from §5 (TTFT + tokens/sec for each model — the 14B model will
   be slower; the question is how much slower on THIS hardware).
4. Decide on correctness-per-second, not correctness alone: a model
   that answers well but takes 60 s per agent step is unusable for
   an interactive product.
5. Record the decision + the numbers in a new ADR (ADR-013).

## 7. Deviations from Phase 1 (this phase's additions)

- `docs/security/`, `docs/observability/`, `docs/performance/`,
  `docs/guides/` are new directories (not in the Phase 1 tree);
  `.github/workflows/` is new (no CI host existed);
  `docker-compose.prod.yml`, `infrastructure/docker/nginx.conf`,
  `infrastructure/docker/frontend.prod.Dockerfile`,
  `infrastructure/scripts/backup-local.ps1` are new files.
- **E2E suite (Phase 1 tree §5, Phase 8 row): partial.** The
  frontend Playwright E2E suite exists (written, never executed).
  The tree's `Nexus.E2E.Tests` .NET project was never created in
  any phase — no full-stack .NET E2E project exists. Recorded here,
  not invented now.
- `tool.configured` audit action is not in the contract §14.2 fixed
  set (contract amendment needed — see §1.2).
- Monitoring overview `Running` = all non-terminal executions (so
  parts sum to Total); stats aggregate in memory (revisit
  server-side past ~10k executions/period) — documented in code.
- AuditLog has no `ActorType` column (derived in the DTO: user if
  `UserId` present, else system).
- Program.cs startup log still says "Phase 5: Memory / RAG" — stale
  string, cosmetic, flagged for a tidy-up pass.

## 8. Files created / changed in Phase 8 (full list)

**Backend (.NET) — NEW:** `Controllers/V1/MonitoringController.cs`,
`Application/Monitoring/DTOs/MonitoringDtos.cs`,
`Application/Monitoring/Queries/MonitoringQueries.cs`,
`Infrastructure/Retention/RetentionPurge.cs`,
`Infrastructure/Retention/RetentionPurgeService.cs`,
`Api/Middleware/SecurityHeadersMiddleware.cs`,
`Api/appsettings.Production.json`,
`tests/Nexus.Infrastructure.Tests/MonitoringTests.cs`,
`tests/Nexus.Infrastructure.Tests/RetentionPurgeTests.cs`,
`tests/Nexus.Security.Tests/MonitoringApiTests.cs`,
`tests/Nexus.Security.Tests/PermissionCoverageTests.cs`,
`tests/Nexus.Security.Tests/SecurityHeadersTests.cs`,
`tests/Nexus.Security.Tests/RateLimitTests.cs`.
**Backend — CHANGED:** `Agents/Commands/AgentCommands.cs`,
`Tools/ToolCommands.cs`, `Knowledge/Commands/KnowledgeCommands.cs`,
`Approvals/Commands/ApprovalCommands.cs`,
`Infrastructure/Approvals/ApprovalExpiryService.cs`,
`Infrastructure/Messaging/ExecutionEventApplier.cs`,
`Api/Hubs/Hubs.cs`, `Infrastructure/DependencyInjection.cs`,
`Api/Program.cs` (retention service + security-headers middleware),
`Api/appsettings.json` (Retention section),
`tests/Nexus.Security.Tests/NexusApiFactory.cs` (comment only).

**AI service (Python) — NEW:** `tests/unit/test_performance_baseline.py`.
**CHANGED:** `tests/unit/test_injection.py` (+5 tests),
`app/security/injection.py` (ruff-format only, no logic change).

**Frontend — NEW:** `features/monitoring/monitoring.service.ts`.
**CHANGED:** `features/monitoring/monitoring.component.ts`,
`core/http/models.ts`, `core/signalr/signalr.service.ts` (comment),
`core/auth/auth.service.ts` (comment),
`assets/i18n/ar.json`, `assets/i18n/en.json` (1 key each).

**Mobile — CHANGED:** `core/signalr/signalr.service.ts` (comment),
`core/auth/auth.service.ts` (comment).

**Infra/CI — NEW:** `.github/workflows/ci.yml`,
`docker-compose.prod.yml`,
`infrastructure/docker/nginx.conf`,
`infrastructure/docker/frontend.prod.Dockerfile`,
`infrastructure/scripts/backup-local.sh`,
`infrastructure/scripts/backup-local.ps1`,
`infrastructure/scripts/phase8-endpoint-coverage.py`.
**CHANGED:** `.gitignore` (`backups/`).

**Docs — NEW:** `docs/runbooks/operations.md`,
`docs/guides/administrator-guide.md`,
`docs/guides/user-guide-ar.md`, `docs/guides/user-guide-en.md`,
`docs/api/03-api-reference.md`,
`docs/architecture/04-as-built.md`,
`docs/observability/dashboards-alerts.md`,
`docs/performance/baselines.md`,
`docs/security/phase8-security-review.md`,
`docs/security/endpoint-permission-coverage.md`,
`docs/handover/phase8.md` (this file).
**NOT edited:** `docs/roadmap/01-phased-plan.md` (coordinator owns
exit-criteria status) and all Phase 1 docs (deltas live in
`04-as-built.md`).

## 9. Cleanup done in this VM

- `frontend/node_modules`, `frontend/dist`, `mobile/node_modules`,
  `mobile/www` removed after successful builds; both
  `package-lock.json` files kept. No other caches/artifacts left.
- No messages sent to Mohamed; nothing communicated outside this
  report chain.
