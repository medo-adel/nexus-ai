# Phase 6 Handover — Workflow Engine

## 1. What was built

### AI service (Python, `ai-service/`)

- **`app/graph/workflow.py`** (NEW): definition model + `validate_workflow_definition`
  (error codes: `invalid_definition`, `invalid_mode`, `empty_workflow`,
  `invalid_on_approval_expired`, `invalid_limits`, `invalid_step`,
  `unknown_agent`, `duplicate_step_id`, `unknown_dependency`,
  `dependency_cycle`, `mode_mismatch`), `topological_order` (Kahn),
  `resolve_templates` (`{{input.*}}` / `{{step-<id>.output...}}`, exact
  template resolves as-is, embedded renders to text, unresolvable →
  `template_error`), `evaluate_condition`, `ready_steps`, completion /
  failure helpers.
- **`app/graph/workflow_builder.py`** (NEW): `build_workflow_graph` — one
  generate+tools node pair per step (`wf_<step-id>`, `wf_<step-id>_tools`),
  START conditional edge to `route_workflow` (ready steps, parallel
  fan-out, or END). Steps enforce limits between steps (max iterations,
  max wall time, per-step timeout), skip cascade on failed/skipped
  dependencies, false condition → skipped StepRecord, approval gate
  BEFORE the step runs (2 approvals when `requires_two_approvals` or
  kind financial/delete), template resolution, step retry up to
  `max_retries` (status `retrying`), output stored per step.
- **`app/graph/state.py`**: `pending_tool_call`, `regenerate_note` (the
  generate/tools split); `workflow_definition`, `workflow_runtime`,
  `side_effect_outcomes` (idempotency outcomes), `approval_required_approvals`,
  `approvals_received`, `workflow_started_at`, `cancel_requested`. Delta
  reducers for `iterations`, union reducer for `approved_approvals`,
  per-step merge reducer for `workflow_runtime` (parallel-branch safety).
- **`app/agents/base.py`** (rewritten): `run_agent_node` (generate half:
  step-approval gate BEFORE the LLM call, LLM + retries + validation +
  token budget; parks validated tool calls as `pending_tool_call`) and
  `run_agent_tools` (tools half: runs tools, holds the tool-approval
  interrupt, makes NO LLM call; modification parks `regenerate_note`).
  **This fixes the Phase 4 open issue "duplicate LLM call on resume"**:
  on resume LangGraph re-enters the tools node only, so the LLM call runs
  exactly once per step (proven by test: research + supervisor LLM each
  called exactly once across approve + resume; email sent once).
- **`app/graph/builder.py`** (rewritten): two nodes per agent with
  `_route_after_generate` / `_route_after_tools`.
- **`app/tools/executor.py`**: `idempotency_store` + `idempotency_key`
  (approval-requiring tools only, `approval_id` excluded, scoped by step
  key) + `peek_replay` (validation + permission guards, NO approval check
  — replay of an already-approved effect) + `ToolCallRecord.idempotent_replay`.
- **`app/graph/runner.py`**: `StartRequest.workflow_definition`;
  workflow graph chosen when a definition is present (resume rebuilds the
  SAME graph); two-approver `resume_approval` (first distinct approval
  stays `waiting_approval`; same user twice refused; `approvals_received_count`
  from .NET trusted over the in-memory list after restart);
  `expire_approval` (Cancel → failed `approval_expired`; Pause → paused;
  never auto-approves); `retry_from_checkpoint` (rewinds via state history
  to the checkpoint before the failing node — returns the snapshot's FULL
  config, because rebuilding it dropped `checkpoint_ns`; completed steps
  are not re-run); `get_or_rehydrate` re-reads through the WORKFLOW graph
  when the state carries a definition (the ad-hoc probe cannot see a
  workflow node's interrupt — this was a real bug found by the restart
  test, fixed here).
- **`app/graph/checkpoints.py`** (rewritten): strict `JsonPlusSerializer`
  allowlist (`GraphState`, `PlanStep`, `StepRecord`, `TokenUsage`,
  `AgentConfigSnapshot`) — **fixes the Phase 4 checkpoint serde warnings**
  for the SQLite path (verified: 0 "unregistered type" warnings on a
  run + rehydrate over the same file).
- **`app/messaging/consumer.py`**: `execution.start` forwards
  `workflowDefinition`; `execution.approval_resumed` forwards
  `approverUserId` + `approvalsReceivedCount`; `execution.retry` calls
  `retry_from_checkpoint` (was a no-op status flip); pause/resume split.
- **`app/api/routes/executions.py` + `app/api/schemas.py`**: `POST /executions`
  accepts `workflow_definition`; new `POST .../retry` (202, 409 unless
  failed) and `POST .../expire-approval` (200, 400 bad outcome, 409 unless
  waiting); `resume-approval` forwards the new fields.
- **`app/evaluation/scorers.py`**: `score_workflow_routing`,
  `score_workflow_retry_without_duplication`, `score_workflow_two_approver`.
- **Tests**: `tests/unit/test_workflow_engine.py` (26 tests) +
  `tests/evals/test_workflow_eval.py` (3 suites, all scores 1.00 on the
  stub provider) + 2 API tests in `tests/unit/test_executions_api.py`
  (workflow start via REST, retry 409, expire-approval validation).
  Version bumped 0.3.0 → 0.4.0 (`pyproject.toml`, `app/main.py`,
  `tests/test_health.py`).
- **9 agents and 3 tools unchanged** (no new agents/tools).

### .NET (`backend/`)

- **Domain** (`src/Nexus.Domain/Workflows/`, NEW): `WorkflowDefinition`
  (versioned; `Status` draft|active|archived, `DefinitionJson`,
  `MaxDurationSeconds`, `MaxIterations`, `OnApprovalExpired`,
  `RequiresApproval`), `Workflow` (instance: Active|Paused|Disabled;
  `ScheduleCron` stored field only), `Task` (Open|InProgress|
  WaitingApproval|Completed|Cancelled; re-open completed → open only).
  `WorkflowStructure` — pure structural validation mirroring the Python
  validator (same rules/codes). `Approval` extended: `RequiredApprovals`
  (1..2), `ApprovalsReceived`, `ApprovalKind`. `Execution` allows
  WaitingApproval → Paused (Pause expiry outcome).
- **Application**: `Workflows/` (DTOs + parser + mapper, commands/queries/
  handlers: create 201 / get `?version=` / list latest-per-family /
  PUT creates a new version / PATCH name-description-status only /
  delete 409 when running executions / execute 202 with Idempotency-Key;
  422 for unknown agentId, non-active agent, cycle, unknown dependency,
  mode mismatch) and `Tasks/` (CRUD + assign 404 for non-member).
  Execute publishes `execution.start` with the full `workflowDefinition`
  JSON. Retry is checkpoint-resume (ADR-012). Two-approver decide (see
  §3). Approval expiry follows the definition's `on_approval_expired`.
  `IAiServiceClient` gained `RetryFromCheckpointAsync` +
  `ExpireApprovalAsync`; `ResumeApprovalAsync` takes approver id +
  received count.
- **Infrastructure**: `WorkflowDefinitionConfiguration` /
  `WorkflowConfiguration` / `TaskConfiguration` + `ApprovalConfiguration`
  (CHECKs for the two-approver columns); `NexusDbContext` DbSets +
  fail-closed query filters; migration `20261129_Phase6WorkflowEngine`
  (3 tables + 3 Approval columns) + snapshot update;
  `ApprovalExpiryService` loads the definition for the expiry outcome;
  `ExecutionEventApplier` reads `requiredApprovals` / `approvalKind`
  from `approval.requested`; **`DependencyInjection` AiServiceUrl fix**
  (see §2); `AiServiceClient` new methods.
- **API**: `WorkflowsController` + `TasksController` (contracts §§8–9, 12).
  No controller for workflow instances (no contract endpoint).
- **Tests**: `Nexus.Domain.Tests/WorkflowDomainTests.cs` (15 tests),
  `Nexus.Application.Tests/Workflows/WorkflowApplicationTests.cs`
  (21 tests), `Nexus.Infrastructure.Tests/WorkflowTenantIsolationTests.cs`
  (3 tests), `Nexus.Security.Tests/WorkflowApiTests.cs` (6 tests).
  Two pre-existing test fakes updated for the new `IAiServiceClient`
  members (`KnowledgeApplicationTests`, `KnowledgeTenantIsolationTests`).
- **Docs**: `docs/decisions/ADR-012.md`, this handover,
  `backend/README.md` + `ai-service/README.md` updated.

## 2. The AiServiceUrl binding investigation (CONFIRMED BROKEN — fixed)

- **Finding:** `DependencyInjection.cs` read ONLY
  `configuration["Nexus:AiServiceUrl"]` (appsettings,
  `http://localhost:8000`). `docker-compose.yml` api service sets the
  flat env var `NEXUS_AI_SERVICE_URL` — .NET does NOT map that to the
  `Nexus:AiServiceUrl` section (that needs `Nexus__AiServiceUrl`), so in
  Docker the env var was ignored entirely. Worse, even the appsettings
  value is wrong in Docker: `localhost:8000` inside the api container
  points at the api container itself, not the ai-service container.
  `HealthEndpoints.cs` read the flat var correctly (inconsistent with DI).
- **Fix:** DI now reads `NEXUS_AI_SERVICE_URL` first, then
  `Nexus:AiServiceUrl`, then `http://localhost:8000`; compose api service
  default changed to `http://ai-service:8000` (the ai-service's own and
  the frontend's lines stay `localhost:8000` — the ai-service uses it for
  itself, the frontend runs in the browser on the host). Verify on device
  (§5.3): the API must reach the AI service in Docker; a failed
  `CancelExecutionAsync` / retry call in the API logs is the symptom if
  this regresses.

## 3. Checkpoint design + two-approver design

- **Checkpoints:** one SQLite file (`NEXUS_CHECKPOINT_DB_PATH`,
  `./data/checkpoints.sqlite`), thread id `execution:<id>`, per-execution
  and per-organization state (the state carries `organization_id`; the
  checkpointer is keyed by execution id, and executions are org-scoped
  in .NET). Resume-after-restart: a second runner rehydrates the record
  AND the pending interrupt from the same file (proven by test — see §4).
- **Retry:** rewinds to the checkpoint before the failing node via state
  history; completed steps are not re-run; recorded side-effect outcomes
  replay (`side_effect_outcomes` persisted to the checkpoint after each
  run; the executor is seeded from them on retry/resume).
- **Two approvers:** .NET history is the durable authority (see ADR-012
  §3). The runner's in-memory check is defence-in-depth only.
- **Cancellation:** `cancel()` stops in-flight agent work (the runner
  cancels the task; the LLM provider checks the cancellation token
  between calls) and records cancelled status + timestamps; a cancelled
  run cannot be resumed or retried.
- **Approval expiry:** 24h; outcome from the definition
  (`on_approval_expired` Cancel|Pause); never auto-approves. Resuming a
  Pause-expired execution is NOT supported in Phase 6 (approval is gone,
  graph stays interrupted — cancel it or start fresh).

## 4. What was verified here (2026-11-29, this VM)

```text
cd ai-service
/tmp/nexus-venv/bin/python -m pytest -q
# 141 passed, 1 warning (starlette TestClient anyio DeprecationWarning only)
#   — 110 pre-existing + 26 workflow unit + 3 workflow eval + 2 new API tests
/tmp/nexus-venv/bin/python -m pytest -q -s tests/evals/test_workflow_eval.py
# Workflow eval routing: score=1.00
# Workflow eval retry-without-duplication: emails sent=1 score=1.00
# Workflow eval two-approver: score=1.00
# 3 passed
/tmp/nexus-venv/bin/python -m ruff check app tests
# All checks passed!
# (ruff format --check reports 40 pre-existing files unformatted — NOT changed here)
```

- Sequential workflow smoke test (3 steps, templates resolved, final
  output assembled) + SQLite serde check (0 unregistered-type warnings;
  rehydration works) via throwaway scripts in `/tmp` (removed).
- .NET (NO SDK in this VM — static checks only, NOT a build):
  - all 9 `.csproj` files XML well-formed (unchanged by this phase);
  - `.cs` brace/paren/bracket balance: all new/edited files balanced
    (verified with a tokenizer-aware checker; the naive checker false-
    positives on raw strings / JSON literals);
  - `docker-compose.yml` YAML valid; `appsettings.json` JSON valid;
  - grep for hardcoded secrets in new/changed code: none found
    (the only `Password=` hit is the pre-existing compose placeholder
    `<redacted>`);
  - env-var consistency: `NEXUS_AI_SERVICE_URL` now read by DI +
    compose api default `http://ai-service:8000` (see §2);
  - file tree vs folder-structure §5 Phase 6 rows: `backend/.../Workflows/`,
    `Executions/`, `Approvals/`; `graph/checkpoints.py` + approval
    interrupts — matches. SignalR progress reuses the Phase 4
    ExecutionHub (`execution.status_changed`); no new hub was needed.

## 5. What MUST be verified on Mohamed's device (PowerShell)

Run from the repo root. Docker Desktop must be **Running** first. Copy
`.env.example` to `.env` if not done yet, and set `NEXUS_SA_PASSWORD`.

### 5.1 .NET build + tests

```powershell
cd backend
dotnet restore
dotnet build Nexus.sln
dotnet test Nexus.sln
```

Expected: build succeeds; **all tests pass** (117 Phase 2–5 tests + the
45 new Phase 6 tests = 162). If a test fails, record the exact failure
in this handover — do not "fix" it by weakening an assertion (especially
the tenant-isolation and two-approver tests).

### 5.2 Migration

```powershell
cd backend
dotnet ef database update --project src\Nexus.Api
dotnet ef migrations add VerifyPhase6NoChanges --project src\Nexus.Api
# Expected: the new migration is EMPTY (no model changes). If it is not
# empty, the hand-written snapshot drifted — fix the snapshot, do not
# hand-edit the model, and record what changed.
dotnet ef migrations remove --project src\Nexus.Api   # remove the empty verify migration
```

Expected: 3 new tables (`WorkflowDefinitions`, `Workflows`, `Tasks`)
with the CHECK constraints and indexes from the migration, plus the 3
new `Approvals` columns (`RequiredApprovals`, `ApprovalsReceived`,
`ApprovalKind`) with their CHECKs. Note the DEVIATION: there is NO
`is_active` column on `WorkflowDefinitions` — the `Status` column
replaces it (ADR-012 §2).

### 5.3 Docker stack + smoke (incl. the AiServiceUrl fix)

```powershell
cd <repo-root>
docker compose up -d --build
docker compose ps
curl.exe -i http://localhost:5000/health
curl.exe -i http://localhost:8000/health
curl.exe -i http://localhost:8000/ready
```

Expected: all containers healthy; `/ready` healthy only when Ollama +
Qdrant + .NET API are up. Then prove the AiServiceUrl fix: start an
execution and cancel it from the API — the API log must NOT show
"AiService cancel failed" (that was the symptom of the broken binding),
and `docker compose logs api | Select-String "AiService"` should show no
connection-refused errors to `localhost:8000`.

### 5.4 Python deps + tests on device

```powershell
cd ai-service
python -m venv .venv
.venv\Scripts\Activate.ps1
pip install -e .[dev]
python -m pytest -q
python -m ruff check app tests
```

Expected: 140 passed, ruff clean.

### 5.5 End-to-end: defined workflow (execute → pause on approval → approve → complete)

Use the API (replace `$ORG` with a real org id and `$TOKEN` with an
owner JWT from login). First create the workflow (agents are seeded at
org creation — agent ids are resolved by type, so `agentId: null` works):

```powershell
$headers = @{ Authorization = "Bearer $TOKEN"; "Content-Type" = "application/json" }
$body = @{
  name = "Weekly Knowledge Report"; description = "Research, draft, review.";
  status = "active"; mode = "sequential";
  steps = @(
    @{ id = "step-1"; name = "Research topic"; agentId = $null; agentType = "research";
       dependsOn = @(); input = @{ topic = "{{input.topic}}" }; requiresApproval = $false;
       requiresTwoApprovals = $false; approvalKind = "standard"; timeoutSeconds = 300; maxRetries = 2 },
    @{ id = "step-2"; name = "Draft report"; agentId = $null; agentType = "documentation";
       dependsOn = @("step-1"); input = @{ research = "{{step-1.output}}" }; requiresApproval = $false;
       requiresTwoApprovals = $false; approvalKind = "standard"; timeoutSeconds = 300; maxRetries = 2 },
    @{ id = "step-3"; name = "Review and send"; agentId = $null; agentType = "reviewer";
       dependsOn = @("step-2"); input = @{ draft = "{{step-2.output}}" }; requiresApproval = $true;
       requiresTwoApprovals = $false; approvalKind = "standard"; timeoutSeconds = 300; maxRetries = 1 }
  );
  limits = @{ maxExecutionTimeSeconds = 3600; maxIterations = 50 };
  onApprovalExpired = "Cancel"; requiresApproval = $false
} | ConvertTo-Json -Depth 6
$wf = Invoke-RestMethod -Method Post -Uri "http://localhost:5000/api/v1/organizations/$ORG/workflows" -Headers $headers -Body $body
$wfId = $wf.id
# Execute:
$exec = Invoke-RestMethod -Method Post -Uri "http://localhost:5000/api/v1/organizations/$ORG/workflows/$wfId/execute" `
  -Headers $headers -Body (@{ input = @{ topic = "Q4 sales" }; priority = "normal" } | ConvertTo-Json)
$execId = $exec.id
# Poll until waiting_approval (step-3 pauses before it runs):
do { Start-Sleep 2; $e = Invoke-RestMethod -Uri "http://localhost:5000/api/v1/organizations/$ORG/executions/$execId" -Headers $headers } while ($e.status -ne "waiting_approval" -and $e.status -notin @("completed","failed"))
# List approvals, decide approve on the pending one, then poll until completed:
$approvals = Invoke-RestMethod -Uri "http://localhost:5000/api/v1/organizations/$ORG/approvals?filter=status:pending" -Headers $headers
$appr = ($approvals.items | Where-Object { $_.executionId -eq $execId })[0]
Invoke-RestMethod -Method Post -Uri "http://localhost:5000/api/v1/organizations/$ORG/approvals/$($appr.id)/decide" `
  -Headers $headers -Body (@{ decision = "approve"; comment = "Looks good." } | ConvertTo-Json)
do { Start-Sleep 2; $e = Invoke-RestMethod -Uri "http://localhost:5000/api/v1/organizations/$ORG/executions/$execId" -Headers $headers } while ($e.status -notin @("completed","failed"))
$e.status  # Expected: completed
$e.steps   # Expected: 3 steps with timestamps + token usage; output contains the report
```

Expected: the execution pauses at step-3 (`waiting_approval`, nothing
in step-3 executed before the approval), approving completes it, and the
execution record shows all 3 steps, token usage, and the final output.
The AI service log must show the research/documentation LLM calls
exactly once each (no duplicate call on resume).

### 5.6 Resume-after-restart proof

```powershell
# Start the workflow from §5.5 again and wait until it is waiting_approval.
# Then restart ONLY the ai-service container (the checkpoint file survives — it is on the ai-service-data volume):
docker compose restart ai-service
# Wait for it to be healthy, then approve the pending approval (same commands as §5.5).
# Expected: the execution completes WITHOUT re-running step-1/step-2
# (check the AI service log: only the reviewer step runs after the restart).
```

### 5.7 Two-approver financial step

Create a workflow whose step has `requiresApproval: true`,
`approvalKind: "financial"` (or `"delete"`), execute it, and:

1. Approve as owner A → the approval stays `pending`
   (`approvalsReceived: 1`, `requiredApprovals: 2`) and the execution
   stays `waiting_approval`.
2. Approve again as the SAME user A → 409 `conflict` ("already approved").
3. Approve as a different owner/admin B → approval `approved`, execution
   resumes and completes.
4. Check the audit: `GET .../approvals/{id}/audit` shows BOTH approve
   decisions.

### 5.8 Retry-without-duplication proof

Use a workflow with an email step (research agent with the email tool)
followed by a database step; make the database step fail transiently
(e.g. stop SQL Server briefly, or use an input the database tool rejects
on first use), then `POST .../executions/{id}/retry`. Expected: the
execution completes, the email was sent EXACTLY ONCE (check the mailbox /
SMTP log), and the audit log entry for the retry says
`retryFrom: "checkpoint"`.

### 5.9 Cancellation

Start a long workflow, then `POST .../executions/{id}/cancel` with a
reason. Expected: status `cancelled` with `completedAt` set, the AI
service stops the in-flight agent work (log shows the run cancelled),
and a later retry returns 409.

## 6. Deviations from Phase 1 (recorded)

1. **AiServiceUrl binding fixed** (§2) — the DI registration + compose
   api-service default changed. Genuinely broken, not a preference.
2. **`is_active` bit → `Status` string** on `WorkflowDefinition`
   (ADR-012 §2).
3. **Retry is checkpoint-resume, not from-start** (ADR-012 §1) —
   supersedes Phase 4 behaviour.
4. **Workflow versions are rows; family = (org, name)** (ADR-012 §4) —
   PUT returns a NEW id.
5. **Workflow instances have no controller** — entity + migration only;
   no contract endpoint exists for instances.
6. **Tasks `createdBy`**: entities §8.1 says NOT NULL; the entity reuses
   the base audit column `CreatedBy` (nullable) and the handler always
   sets it (`Guid.Empty` = "system" for agent-created tasks).
7. **Task statuses**: entities §8.1 includes `WaitingApproval`; contract
   §12.1 lists only open/in_progress/completed/cancelled. The domain
   accepts all five; the API accepts all five.
8. **Task priorities**: entities §8.1 includes `Urgent`; contract §12.1
   lists low/normal/high. The API accepts all four.
9. **Contract §8.1 `status` vs entities §7.1 `is_active`** — resolved in
   favour of the contract (see #2).
10. **Python: generate/tools node split + strict checkpoint serde**
    (ADR-012 §6) — fixes two Phase 4 open issues; all 110 pre-existing
    Python tests still pass unchanged.
11. **Workflow definition casing (found during final verification):**
    the Python Pydantic models required snake_case keys (`agent_type`,
    `depends_on`, ...) while the .NET serializer and the contract (§8.1)
    use camelCase (`agentType`, `dependsOn`, ...) — a .NET-sent definition
    would have failed validation in the AI service (`agent_type` missing).
    Fixed on the Python side with camelCase aliases +
    `populate_by_name=True` (both casings accepted; proven by the
    `test_camel_case_contract_definition_runs_end_to_end` test), and the
    .NET serializer now emits contract camelCase consistently
    (`onApprovalExpired` / `requiresApproval`).

## 7. Open issues (carried forward)

From Phase 4/5, updated:

1. ~~Duplicate LLM call on resume~~ — FIXED (§1, ADR-012 §6).
2. ~~Checkpoint serde warnings~~ — FIXED for the SQLite path (strict
   allowlist). `MemorySaver()` constructed directly in old tests still
   uses the default serde (warnings only in test logs).
3. Pause/resume are between-steps only; they do not stop a running graph
   invocation. (Cancellation DOES stop in-flight work in Phase 6.)
4. AI internal API has no auth in v1 (localhost only).
5. General-model recommendation still open (decide BY EVALUATION, never
   by hardcoding).
6. Live DuckDuckGo search unverified (TLS interception in the build VM).
7. `RabbitMQ.Client 7.1.2` + `pyodbc 5.2.0` unverified on device.
8. `/ready` wording differs slightly between .NET API and AI service.
9. SignalR groups are notification-only.
10. Execution-event Redis dedup still in-memory (only document events
    moved to Redis in Phase 5).
11. Qdrant vector size 768 is EXPECTED, not verified (verify against
    running `nomic-embed-text:latest` before first real ingestion).
12. .NET build/test/migration never ran in this VM (no SDK/Docker); must
    pass on Mohamed's device (§5.1–5.2).
13. Grounded answers are extractive in v1. 14. No OCR for scanned documents.
    15. Hard delete 30 days after soft delete has no background job yet.
    16. In-memory dedup/idempotency fallbacks are single-instance only.
17. ~~`Nexus:AiServiceUrl` vs `NEXUS_AI_SERVICE_URL` mismatch~~ — CONFIRMED
    broken, FIXED (§2). Verify on device (§5.3).
18. Delete with unreachable AI service returns `indexing_failed` after
    SQL delete (Qdrant points may linger).
19. **NEW (Phase 6):** resuming a Pause-expired execution is NOT
    supported (approval is gone, graph stays interrupted; cancel it or
    start fresh).
20. **NEW (Phase 6):** the retry fallback re-issues from the start only
    when the checkpoint retry reports false AND the AI record is not
    already running — if the AI service is unreachable at retry time,
    the from-start re-issue happens when it comes back AND the queued
    `execution.retry` command may also resume from the checkpoint; the
    second path is a safe no-op, but the two paths racing is worth
    watching in the logs on first use.
21. **NEW (Phase 6):** workflow `PUT` returns a new id (see §6 #4) —
    clients must use the returned id; the old version id still resolves
    the family for GET `?version=`.
