# As-built addendum (Phase 8)

Phase 1 (`docs/roadmap/01-phased-plan.md`, `docs/architecture/*`,
`docs/api/*`, `docs/database/*`) is the design. This file records
where the built product differs from it, with the reason for each
delta. It does **not** rewrite history: the Phase 1 docs stay as
written; this file is the correction layer. Each section points at
the phase handover that first recorded the delta.

## Phase 4 — agent engine (`docs/handover/phase4.md` §6, 13 items)

1. `CreateOrganizationCommandHandler` injects `IAgentSeeder` — org
   creation is the only place every org is born, so seeding the 9
   agents there guarantees every org has them from first login.
2. `ApiControllerBase` maps `approval_expired` → 410 and
   `unprocessable` → 422 (handlers return those codes).
3. `ExecutionStep.StepKey` added (entities §8.3 has no step-id
   string); the AI service's step id is the contract §9.2 `stepId`.
4. `Approval.RequestedByUserId` nullable (entities §10.1 says NOT
   NULL) — null renders as the contract's `"system"` requester.
5. Approval expiry outcome = Cancel by default (the contract's
   `on_approval_expired` lives on workflow definitions, which did
   not exist until Phase 6).
6. Retry was from-start in Phase 4 (superseded in Phase 6 by
   checkpoint-resume, ADR-012 §1).
7. Dedup is in-memory (contract's Redis dedup key deferred; see
   ADR-010.5). State writes are idempotent by construction.
8. No SignalR Redis backplane (messaging §4.2; ADR-010.4).
   Single-instance local deployment.
9. `maxIterations` rides in the agent memory JSON (no column exists
   for it in entities §6.2).
10. One agent row per (org, agent_type) — contract §6.3
    multi-agent-per-type deferred, per entities §6.1.
11. Org-level tool switch implemented as the additive
    `OrganizationToolSettings` table (the doc has no such table).
12. Tool codes canonicalised to the contract
    (`web_search`, `email`, `database_readonly`); the entities doc
    §6.3 examples differ.
13. Execution start is ad-hoc (`POST .../executions`); the
    workflow-based execute arrived with workflow definitions in
    Phase 6.

## Phase 5 — memory / RAG (`docs/handover/phase5.md` §6)

1. `KnowledgeDocument.ErrorCode` added (contract §10.1 error object
   is `{code, message}`; entities §9.1 has only `error_message`).
2. Upload 202 `id` is the new version row's id (entities §9.1 row
   model kept; the logical document is `LogicalDocumentKey`).
   Recorded in ADR-011 §3.
3. `ApiControllerBase` maps `file_too_large` → 413,
   `unsupported_media_type` → 415, `service_unavailable` → 503.
4. Size/type checks live in the upload handler, not the validator
   (the validator maps everything to 400, which would hide 413/415).
5. `IAgentConfigSnapshotBuilder` extracted from Phase 4 code (shared
   by the ask handler; no behaviour change).
6. `IRealtimeNotifier` gained `DocumentStatusChangedAsync` (additive).
7. Execution-event dedup stays in-memory; Redis dedup was
   implemented for the document-event stream only (ADR-011 §6).
8. `LocalFileStorage` reads `NEXUS_KNOWLEDGE_STORAGE_PATH` first
   (flat `NEXUS_*` env-var convention).

## Phase 6 — workflows engine (`docs/handover/phase6.md` §6)

1. **AiServiceUrl binding fixed** — the DI registration read the
   wrong source; the compose api-service default was corrected.
   Genuinely broken, not a preference.
2. `is_active` bit → `Status` string on `WorkflowDefinition`
   (ADR-012 §2, contract §8.1 wins over entities §7.1).
3. Retry is checkpoint-resume, not from-start (ADR-012 §1).
4. Workflow versions are rows; family = (org, name) (ADR-012 §4) —
   `PUT` returns a **new** id.
5. Workflow instances have no controller — entity + migration only.
6. Tasks `createdBy`: entities §8.1 says NOT NULL; the entity reuses
   the nullable base audit column and the handler always sets it
   (`Guid.Empty` = "system").
7. Task statuses include `WaitingApproval` (entities) beyond the
   contract §12.1 four; the API accepts all five.
8. Task priorities include `Urgent` (entities) beyond the contract
   §12.1 three; the API accepts all four.
9. Python: generate/tools node split + strict checkpoint serde
   (ADR-012 §6) — fixes two Phase 4 open issues.
10. Workflow definition casing: Python models now accept camelCase
    aliases (`populate_by_name=True`); .NET emits contract camelCase.

## Phase 7 — web + mobile UI (`docs/handover/phase7.md` §6)

1. **No Monitoring/Billing controller existed** (contract §§14–15
   unimplemented — a Phase 3–6 gap). The UI derived counts from list
   endpoints and showed the audit log as unavailable. **Fixed in
   Phase 8 for §14** (see below); §15 billing still unimplemented
   (pricing undecided).
2. **SignalR document events:** backend sent `document.status_changed`
   instead of the contract's `document.ingestion_completed/failed`;
   the client subscribed to both. **Fixed in Phase 8:** the backend
   now emits both names.
3. **DTO shapes differ from the contract text** (backend
   authoritative): knowledge document `title`/`fileSizeBytes`/
   `fileType`/`originalFileName`; chunks `chunkIndex`/`chunkText`;
   memory entries `memoryType`/`contentText`/`scope`; tasks carry
   `assigneeId` as a string and `createdBy` as a name. Frontend
   models match the backend DTOs.
4. **i18n: JSON dictionaries, not `$localize`** — matches the Phase 1
   folder tree, so no ADR. 349 keys in each of ar/en (348 + 1 added
   in Phase 8: `monitoring.auditLogEmpty`).
5. **Workflow authoring is a JSON form, not a visual builder.**
6. **Mobile sharing is a copy, not a library** — `mobile/src/app/core`
   is copied from the frontend; when the web copy changes, copy it
   to mobile too (done in Phase 8 for the SignalR comment and the
   auth-service token comment).
7. **Playwright install approval timed out** — unit/E2E suites were
   written but never executed (carried as a device/CI step; see
   handover §7).
8. **Tokens in localStorage** — flagged for Phase 8 review; resolved
   as an accepted risk with compensating controls (see the security
   review). No `innerHTML` / `bypassSecurityTrust` anywhere in the
   apps (Angular default escaping is the XSS baseline).

## Phase 8 — production readiness (this phase)

1. **Monitoring gap-fill (contract §14):** new `MonitoringController`
   + queries + DTOs (`overview`, `audit-log` list/get,
   `executions/stats`, `agents/stats`, `health` §14.5), all under
   `monitoring.read`. Billing (§15) deliberately NOT implemented.
2. **Audit completeness:** agent create/update/delete and tool
   configure now write audit rows; action names aligned to the §14.2
   fixed set (`approval.approved/rejected/modification_requested`,
   `knowledge.document.uploaded/deleted`); expiry and terminal
   execution events now audited. New action `tool.configured` is
   NOT in the §14.2 fixed set (the contract lists no tool action) —
   contract amendment needed.
3. **SignalR alignment:** `document.status_changed` AND the contract
   names are now both emitted.
4. **Retention purge implemented** (entities §4 — was "not yet
   built"): `RetentionPurge` + hosted service, disabled + dry-run by
   default. Known limits: memory Qdrant points are not deleted (no
   AI-service endpoint); execution-step output is not truncated
   (32,768-char limit chosen but not applied — truncating mid-JSON
   would corrupt stored output).
5. **Security headers middleware** added (CSP `default-src 'none'`
   on the API; production nginx carries the SPA CSP).
6. **Production deployment:** `docker-compose.prod.yml` +
   multi-stage nginx frontend image + `appsettings.Production.json`.
   The dev image (`ng serve`) must never be used for production.
7. **CI:** GitHub Actions (`.github/workflows/ci.yml`) — Python,
   .NET, migration-drift check, frontend (build + Karma + Playwright
   E2E), mobile, tag-triggered releases.
8. **Backup scripts:** `backup-local.sh` / `.ps1` (SQL .bak + Qdrant
   snapshots + knowledge files). Restore is documented, not yet
   rehearsed live.
9. **Observability:** dashboards/alerts defined as a document
   (`docs/observability/dashboards-alerts.md`); no metrics pipeline
   exists yet — thresholds are TBD from device baselines, never
   guessed.
10. **Performance:** stubbed baselines measured in CI
    (`test_performance_baseline.py`); device procedure + results
    template in `docs/performance/baselines.md`.

## Still open (carried, not resolved in Phase 8)

- Billing/pricing model (blocks selling, not technical readiness).
- Hosting/domain + TLS (local Docker remains the target).
- General LLM model for Supervisor/Planning/Research (decide by
  evaluation; procedure in the handover).
- Hardware floor (decided by the device baseline run).
- Qdrant image is `latest` (unpinned) in compose.
- AI internal API has no auth (localhost only).
- No SignalR Redis backplane; in-memory dedup (single instance).
- Pause-expired resume not supported; retry fallback race to watch.
