# Phase 7 Handover — Frontend (7A Web) + Mobile (7B Ionic)

## 1. What was built

### 7A — Web (`frontend/`, Angular 20)

**Core** (`src/app/core/`):
- `config/app-config.service.ts` — runtime config loaded at bootstrap from
  `src/assets/app-config.json` (`apiBaseUrl`, `signalRBaseUrl`; default
  `http://localhost:5000`). The single seam for the API host: no feature
  code hardcodes a host (verified by grep — only this file and the JSON
  mention `localhost`).
- `http/api-client.ts` + `models.ts` — typed versioned client (`/api/v1`),
  `X-Correlation-ID` per request, `Accept-Language`, error-envelope →
  `ApiError` (contract §3.5), pagination/filter/sort params (§3.7),
  `Idempotency-Key` helper (§3.8), multipart upload, unauthenticated
  `/health` liveness. Models match the **backend DTOs as serialised**
  (checked against `backend/src/Nexus.Application/**/DTOs`), not only the
  contract text — see §6 for the differences found.
- `auth/` — login/refresh/logout/me/change-password (§4), token storage,
  JWT decode (`sub`, `organization_id`, `role`, `permission`, `org_lang`,
  `user_lang`), permission/role signals; interceptor: Bearer +
  correlation ID + language, 401 → single-flight refresh once → retry,
  refresh failure → logout; `authGuard` + `permissionGuard` (UX only —
  server enforces).
- `i18n/` — JSON-dictionary `TranslateService` + `| t` pipe (see §3);
  `assets/i18n/ar.json` + `en.json`, 348 keys each, identical key sets
  (verified by script). Arabic default, RTL via `document.dir`.
- `theme/` — dark/light persisted, `.dark-theme` on `<html>`.
- `signalr/` — ExecutionHub / ApprovalHub / NotificationHub clients,
  auto-reconnect, `join_execution`/`leave_execution`, subjects for
  `execution.status_changed`, `step_completed/failed`, `completed/failed`,
  `approval.requested/decided/expired`, `document.status_changed` (see §6.3).

**Features** (`src/app/features/`, one lazy route per feature):
- `auth` — login (language/theme switch on the login card).
- `dashboard` — counts derived ONLY from existing list endpoints
  (agents, executions, approvals, knowledge); no `/monitoring/overview`
  call exists because the backend has no such endpoint (§6.1).
- `organizations` — org settings (name, default language), users
  list/invite/role assign/remove, roles list with permissions.
- `agents` — list, detail (LLM, tools, limits), configure (status/model),
  execution history (§6.8).
- `workflows` — list, detail (steps, approval flags, two-approver flags),
  execute with JSON input + priority, execution history. Note shown:
  PUT creates a new version with a NEW id.
- `executions` — list with status filter + pagination, detail with live
  steps via SignalR, token usage, cost estimate, error details, output,
  pause/resume/cancel/retry with the contract's 409 rules surfaced
  honestly (e.g. pause on `waiting_approval` is refused by the API and
  the UI explains it; Pause-expired resume is not offered).
- `knowledge` — documents list, upload (50 MB / type validated
  client-side, server 413/415 surfaced), versions, chunks, live status
  via `document.status_changed`; `qa` — ask → 202 → poll execution +
  SignalR `execution.completed` → answer with citations + report view
  (question, answer, citations incl. version/page, token usage,
  execution id) + conversation history (view/delete).
- `approvals` — inbox with live 24h expiry countdown, detail (payload,
  required vs received approvals, two-approver note), approve / reject /
  request-modification (comment required for reject/modify), per-approval
  audit (§13.6), live updates via ApprovalHub.
- `tasks` — list, status change (incl. re-open from completed), pagination.
- `monitoring` — `/health` liveness + derived counts + an explicit
  "audit log not available" notice (§6.1). No fake audit data.
- `settings` — profile, per-user language override (also persisted
  server-side via PATCH user), theme, change password.
- `shared/components/shared-ui.ts` — loading, error panel, empty state,
  confirm dialog, `ApiError` → i18n key mapping.

**Tests**:
- Unit (Karma/Jasmine, `src/**/*.spec.ts`): error-envelope mapping
  (409/410/network), i18n load/fallback/RTL/interpolation, knowledge
  file validation (50 MB boundary, types), auth JWT permission
  extraction. `karma.conf.js` added (ChromeHeadless, no-sandbox).
- E2E (Playwright, `e2e/`): first-use-case flow (login → upload → ask →
  cited answer → report) and approval flow (inbox → approve), both
  against **mocked API responses** (`page.route`). `playwright.config.ts`
  serves the app with `npm start`.
- `tsconfig.app.json` / `tsconfig.spec.json` split added (the Phase 2
  skeleton had a single `tsconfig.json` that the build used, which broke
  the build once `.spec.ts` files existed).

### 7B — Mobile (`mobile/`, Ionic + Capacitor — NEW)

- `package.json`, `angular.json`, `tsconfig*.json`, `capacitor.config.ts`
  (`appId ai.nexus.mobile`, `webDir www`, `server.cleartext: true` for
  plain-http LAN access), `src/` (Ionic standalone components).
- Scope only: login, Knowledge Q&A with citations + report view,
  approval inbox (decide + expiry countdown + two-approver display),
  execution status view (live via SignalR). No admin, no workflow
  definition, no upload, no monitoring — web-first by design.
- Sharing: `src/app/core/` and the three feature services are **copies**
  of the web code, each marked `COPIED from frontend/...` at the top;
  i18n JSONs are identical copies. No shared workspace library exists
  in Phase 7 (would restructure the repo); rule is in `mobile/README.md`:
  if the web copy changes, copy it here too. Only intentional difference:
  the theme service also toggles Ionic's `ion-palette-dark`.
- LAN mechanism (documented in `mobile/README.md`): phone + host on the
  same LAN; API base URL is the config value in
  `src/assets/app-config.json` set to the host's LAN IP with the same
  port 5000 (e.g. `http://192.168.1.10:5000`); Windows Firewall must
  allow inbound TCP 5000; verify via the phone browser on
  `http://<LAN-IP>:5000/health` first. Offline behaviour: unreachable
  server shows the network error, no cached data presented as live, no
  offline queue (see README).

### Docs
- `frontend/README.md` rewritten (what it is / is not, config seam,
  scripts, tests, i18n + SignalR decisions, versions).
- `mobile/README.md` (scope, LAN mechanism, offline behaviour, how to
  run, sharing rule, versions).
- This handover. `.gitignore` gained `www/` (mobile build output) and
  `coverage/`.
- No ADR added: no locked decision changed (i18n follows the Phase 1
  tree's `assets/i18n/ar.json + en.json`; see §3).

## 2. Dependency versions (all VERIFIED by install + build in this VM)

| Package | Version installed | Note |
|---|---|---|
| Angular (core/common/router/forms/…) | 20.2.4 (`~20.2.0`) | All `@angular/*` must share one minor: npm's exact peer deps fail otherwise (first install attempt with mixed `^20.0.0`/`^20.2.0`/`^20.3.0` failed ERESOLVE; `~20.2.0` everywhere resolved). `@angular/cdk` has no 20.3 release. |
| Angular Material / CDK | 20.2.14 (`~20.2.0`) | |
| @angular/animations | 20.2.4 | Added: `provideAnimations()` needs it; was missing from the skeleton. Deprecated in v22 in favour of `animate.enter/leave` — not migrated (out of scope). |
| @microsoft/signalr | 9.0.19 (`^9.0.6`) | |
| TypeScript | 5.8.3 (`~5.8.0`) | Phase 2 pin kept. |
| rxjs / zone.js | 7.8.1 / 0.15.1 | |
| @playwright/test (web devDep) | 1.65.1 (`^1.55.0`) | |
| @types/jasmine (web devDep) | 5.1.0 | Added for spec typechecking. |
| Ionic | 8.8.21 (`~8.8.0`) | Mobile only. |
| Capacitor core/cli | 8.6.3 (`^8.0.0`) | Mobile only. |
| ionicons | 8.0.0 | Mobile only. |

`package-lock.json` exists for both apps (exact tree). `node_modules/`
was removed before handover (web was 392 MB); `npm install` must run on
the target device.

## 3. Decisions

1. **i18n: JSON dictionaries, NOT `$localize`.** The Phase 1 tree already
   expects `assets/i18n/ar.json + en.json`; a runtime-loaded dictionary
   lets the language switch without a rebuild and keeps one file per
   language for translators. No deviation from Phase 1 — no ADR needed.
2. **Tests: Karma/Jasmine for unit** (already configured in the skeleton's
   `angular.json`) **+ Playwright for E2E** (mocked API). E2E against the
   live stack is a device-run variant, not a second suite.
3. **Mobile sharing: copy, not a shared library** (see §1 7B). Documented
   in `mobile/README.md`.
4. **Monitoring/billing: no invented endpoints.** Where the backend lacks
   an endpoint the UI derives from existing endpoints or says so (§6.1).

## 4. What was verified here (this VM, 2026-11-29)

```text
cd frontend
npm install --no-audit --no-fund
# added 922 packages (then +4 for @angular/animations, +1 for @types/jasmine); exit 0
npx ng build
# Application bundle generation complete. Initial total 558.50 kB (140.93 kB gzipped).
# One lazy chunk per feature route (dashboard, organizations, agents,
# workflows, executions, knowledge, approvals, monitoring, settings).
npx tsc -p tsconfig.spec.json --noEmit
# exit 0 — all 4 spec files typecheck.

cd ../mobile
npm install --no-audit --no-fund
# added 983 packages; exit 0
npx ng build
# complete; output in mobile/www/ (only template warnings about
# optional-chain/?? on non-nullable types — cosmetic, see §7.3).

# Static checks:
python3 -c "json.load(ar.json); json.load(en.json)"  # i18n JSON valid
# ar/en key sets identical: 348 keys each, 0 missing either way.
grep -r localhost frontend/src mobile/src
# only src/assets/app-config.json + AppConfigService DEFAULT_CONFIG (the seam).
grep -rn "this.http.(get|post|...)" frontend/src/app mobile/src/app
# no direct HttpClient calls outside ApiClient / config load / i18n load.
# Every API path traced to a contract endpoint (§§4-13); no /monitoring/*,
# no /billing/*, no unversioned calls. Full list in §5 of this handover.
grep -rniE "password\s*=\s*['\"]...|api[_-]?key..." frontend/src mobile/src
# no hardcoded secrets / API keys found.
```

**NOT verified here (blocked, see §5):**
- `npm test` (Karma) — no Chrome/Chromium in this VM.
- `npm run test:e2e` (Playwright) — browser download NOT performed:
  `npx playwright install chromium` was attempted and its approval
  request was not answered in time, so the install did not run. **This
  still needs approval** — see §5.1. Do not treat the unit/E2E suites
  as passed; they are written and typechecked, not executed.
- `ng serve` + a live browser run — no browser in this VM.
- Any live-stack run — no Docker / .NET SDK in this VM.

## 5. What MUST be verified on Mohamed's device (PowerShell)

Docker Desktop must be **Running** first, and the stack up
(`docker compose up -d --build` from the repo root; Phases 3–6
verification in `docs/handover/phase6.md` §5 must already be green).

### 5.1 Install the test browser (APPROVAL STILL NEEDED)

The Playwright Chromium download was attempted in the build VM and its
approval request timed out unanswered, so it never ran. Approve and run:

```powershell
cd frontend
npx playwright install chromium
```

(Or install Google Chrome and set `$env:CHROME_BIN = "C:\Program Files\Google\Chrome\Application\chrome.exe"` for Karma.)

### 5.2 Web: install, build, unit tests

```powershell
cd frontend
npm install
npm run build
npm test
```

Expected: install succeeds; build succeeds (initial bundle ≈ 560 kB);
**all unit tests pass** (4 spec files: error-envelope mapping, i18n,
knowledge file validation, auth JWT permissions). If Karma cannot find
Chrome, set `CHROME_BIN` (see §5.1).

### 5.3 Web: serve + first-use-case flow (Arabic AND English)

```powershell
cd frontend
npm start
# open http://localhost:4200 in the browser
```

1. Log in as an organization Owner. The app opens in **Arabic, RTL**.
   Switch to English from the toolbar; switch back.
2. Knowledge → upload a PDF (Arabic or English), wait for status
   `indexed` (it updates live; if it stays `uploaded`/`processing`,
   check the AI service / ingestion — not a UI bug until proven).
3. Knowledge → Ask: ask a question the document answers. Expected: a
   cited answer with at least one citation (document name, version,
   chunk id, excerpt) and the report view (question, answer, citations,
   token usage, execution id).
4. Ask a question the documents do **not** answer. Expected: the
   assistant says so (no invented answer).
5. Repeat steps 3–4 in English (switch language, ask in English).
6. Executions → open the Q&A execution: status `completed`, steps,
   token usage, cost estimate `0 USD (local-compute)`.

### 5.4 Web: approval flow

1. Run a workflow with an approval step (Phase 6 handover §5.5), or ask
   a question that triggers an approval-gated step.
2. Approvals → the pending approval appears (live, via SignalR) with a
   24h expiry countdown and `0/1` received.
3. Open it → approve with a comment. Expected: status `approved`,
   execution resumes and completes; the audit shows the decision.
4. Two-approver case (§5.7 of the Phase 6 handover): after the first
   approval the approval stays `pending` with `1/2` and the execution
   stays `waiting_approval`; a second, different approver completes it;
   the same user approving twice gets `409 conflict`.
5. Reject (with comment) → execution fails with `approval_rejected`.
   Request-modification (with comment) → step re-runs once.

### 5.5 Web: E2E (mocked API, then optionally live)

```powershell
cd frontend
npm run test:e2e
```

Expected: both specs pass (first-use-case + approval flow) against the
mocked API. For a live-stack E2E run, remove the `page.route` mocks in
`e2e/*.spec.ts` first and start the Docker stack — that variant has not
been run anywhere yet.

### 5.6 Mobile: install, build, web preview

```powershell
cd mobile
npm install
npm run build
npm run serve
# open http://localhost:8100 — log in, ask a question, open approvals
```

Expected: build succeeds; the preview logs in and the Q&A + approvals
+ executions pages work against `http://localhost:5000`.

### 5.7 Mobile: physical device on the LAN

```powershell
# 1. Host LAN IP:
(Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' }).IPAddress
# 2. Allow inbound TCP 5000 (once):
New-NetFirewallRule -DisplayName "NEXUS API LAN" -Direction Inbound -Protocol TCP -LocalPort 5000 -Action Allow
# 3. From the phone browser: http://<LAN-IP>:5000/health must answer.
cd mobile
# 4. Edit src/assets/app-config.json -> apiBaseUrl/signalRBaseUrl = http://<LAN-IP>:5000
npm run build
npx cap sync
npx cap open android
# Run from Android Studio on a device on the same Wi-Fi.
```

Expected: login works on the device; Q&A returns a cited answer;
approvals can be decided from the phone; execution status is live.
If the phone browser cannot reach `/health`, fix the network/firewall
first — the app cannot work without it.

## 6. Deviations / gaps found (backend vs contract — recorded, NOT worked around in the UI)

1. **No MonitoringController / BillingController in the backend.**
   Contract §§14 (overview, audit-log, execution/agent stats,
   authenticated health) and 15 (billing, usage) have **no implemented
   endpoints** — no controller files, no routes. This is a Phase 3–6
   gap. The UI does not invent these endpoints: dashboard/monitoring
   derive from existing list endpoints and the audit log is shown as
   unavailable. Phase 8 (or a Phase 6 follow-up) must implement
   `GET .../monitoring/overview`, `.../monitoring/audit-log`,
   `.../monitoring/executions/stats`, `.../monitoring/agents/stats`,
   `.../monitoring/health`, and the §15 billing endpoints before those
   screens can show real data. Until then the monitoring screen's
   derived numbers are first-page counts (100 rows max), not org totals.
2. **SignalR: `document.status_changed` instead of the contract names.**
   The backend's `RealtimeNotifier.DocumentStatusChangedAsync` sends
   `document.status_changed` with payload `{documentId, version,
   chunkCount?|error?}`; the contract (§5.4) says
   `document.ingestion_completed` / `document.ingestion_failed`. The
   client subscribes to both names. Also, the backend's
   `execution.status_changed` payload carries `workflowId: null` and
   `currentStepId: null` — the UI never relies on them.
3. **DTO shapes differ from the contract text (backend is authoritative
   in the code):** knowledge document is `title`/`fileSizeBytes`/
   `fileType`/`originalFileName` (contract §10.1 says
   `fileName`/`sizeBytes`); chunks are `chunkIndex`/`chunkText` with no
   `page` (contract §10.8 says `index`/`text`/`page`); memory entries
   are `memoryType`/`contentText`/`scope` (contract §11.5 says
   `type`/`content`); tasks carry `assigneeId` as a string and
   `createdBy` as a name. The frontend models match the backend DTOs.
4. **i18n: JSON dictionaries, not `$localize`** — matches the Phase 1
   tree, so no ADR (see §3.1).
5. **Workflow authoring is a JSON form, not a visual builder.** The
   workflow detail screen shows steps and executes; creating/editing a
   definition is a JSON document matching contract §8.1 (the UI has no
   create/edit form for steps in Phase 7 — a visual builder was never
   in the Phase 7 scope). If Mohamed wants a builder, that is new scope.
6. **Mobile sharing is a copy, not a shared library** (§3.3, §1 7B).

## 7. Open issues (carried forward + new)

From Phase 6 (still open, unchanged): 3 (pause/resume between-steps
only), 4 (AI internal API has no auth), 5 (general-model decision by
evaluation), 6 (live DuckDuckGo unverified), 7 (`RabbitMQ.Client 7.1.2`
+ `pyodbc 5.2.0` unverified on device), 8 (`/ready` wording differs),
9 (SignalR groups notification-only), 10 (execution-event Redis dedup
still in-memory), 11 (Qdrant vector size 768 expected, not verified),
12 (.NET build/test/migration never ran in this VM), 13 (grounded
answers extractive in v1), 14 (no OCR), 15 (hard delete has no job),
16 (in-memory dedup/idempotency single-instance only), 18 (delete with
unreachable AI service leaves Qdrant points), 19 (Pause-expired resume
not supported — UI says so), 20 (retry fallback race to watch), 21 (PUT
returns a new workflow id — UI uses the returned id).

New in Phase 7:
1. **Monitoring + billing endpoints missing** (§6.1) — the biggest gap:
   audit log, overview, stats, authenticated health, billing have no
   backend. Dashboard/monitoring numbers are first-page derivations.
2. **SignalR document event name differs from the contract** (§6.2).
3. **Unit + E2E suites written but never executed** — no browser in this
   VM; the Playwright Chromium install still needs approval (§4, §5.1).
   `ng test` and `npm run test:e2e` must pass on the device before the
   phase is called verified.
4. **No live-browser verification of any screen** — `ng serve` + the
   first-use-case and approval flows must be run on the device (§5.3–5.4).
5. **Mobile never ran on a physical device** — LAN reachability (§5.7)
   is documented but unproven; `npx cap add android` has not been run
   (no Android SDK in this VM, and the android folder is intentionally
   not committed).
6. **Cosmetic template warnings** in both builds: `?.`/`??` on
   non-nullable types (e.g. `e.tokenUsage?.totalTokens` where the model
   says non-null). Harmless; clean up opportunistically.
7. **Access/refresh tokens in `localStorage`** (no httpOnly cookie in
   the v1 contract) — accepted for Phase 7; revisit in Phase 8's
   security review.
8. **Dashboard/monitoring counts are capped at 100 rows** (first page)
   until the §14 endpoints exist.

## 8. Files created / changed

**Web — created:** `frontend/src/assets/app-config.json`,
`frontend/src/assets/i18n/ar.json`, `en.json`,
`frontend/src/app/core/{config/app-config.service,http/api-client,http/models,http/api-client.spec,auth/auth.service,auth/auth.service.spec,auth/auth.interceptor,auth/guards,i18n/translate.service,i18n/translate.service.spec,i18n/translate.pipe,theme/theme.service,signalr/signalr.service}.ts`,
`frontend/src/app/shared/components/shared-ui.ts`,
`frontend/src/app/features/{auth,dashboard,organizations,agents,workflows,executions,knowledge,approvals,monitoring,settings,tasks}/**`
(11 features: component + routes + service each; knowledge also has
`qa.component.ts` + `knowledge.service.spec.ts`),
`frontend/karma.conf.js`, `frontend/playwright.config.ts`,
`frontend/e2e/{mocks,first-use-case.spec,approval-flow.spec}.ts`,
`frontend/tsconfig.app.json`, `frontend/tsconfig.spec.json`.
**Web — changed:** `frontend/package.json` (deps + scripts),
`frontend/package-lock.json` (new), `frontend/angular.json`
(tsConfig split + karmaConfig), `frontend/src/main.ts`,
`frontend/src/app/{app.component,app.config,app.routes}.ts`,
`frontend/src/styles.scss` (Material light/dark theme),
`frontend/src/index.html` (`lang="ar" dir="rtl"`),
`frontend/README.md` (rewritten), `.gitignore` (`www/`, `coverage/`).
**No backend, AI-service, docs/roadmap, or Phase 3–6 code was changed.**

**Mobile — created (whole `mobile/` tree):** `package.json`,
`package-lock.json`, `angular.json`, `tsconfig.json`,
`tsconfig.app.json`, `capacitor.config.ts`, `README.md`,
`src/{main.ts,index.html,styles.scss,favicon.ico}`,
`src/assets/{app-config.json,i18n/ar.json,i18n/en.json}`,
`src/app/{app.component,app.config,app.routes}.ts`,
`src/app/core/**` (copies, see §1), `src/app/features/{auth/login.page,
knowledge/qa.page,approvals/approvals.page,executions/executions.page}`
(+ routes + copied services).

**Docs:** this file (`docs/handover/phase7.md`).
