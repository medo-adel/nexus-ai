# Phase 4 Handover — Agent Engine

> **Date:** 2026-11-29
> **Scope:** Phase 4 ONLY (Agent Engine). No RAG, no long-term/episodic memory,
> no workflow definitions/templates, no frontend, no two-approver rule, no billing.
> **Status:** Built. Python verified here (51 tests green). **.NET NOT verified
> here** — no .NET SDK / no Docker in this VM; everything .NET must be
> compiled and tested on Mohamed's device (exact commands below).

## 1. What was built

### 1.1 AI service (Python, `ai-service/`)

- **One stateful LangGraph** (`app/graph/`): `state.py` (typed Pydantic
  `GraphState`, `plan_index` = NEXT step to run), `builder.py` (9 nodes:
  supervisor, planning, research, developer, database, testing, reviewer,
  documentation, analyst; START→supervisor; reviewer→documentation→END),
  `routing.py` (pure routing + `plan_from_findings`, caps plan at 5 steps),
  `checkpoints.py` (`AsyncSqliteSaver` over `NEXUS_CHECKPOINT_DB_PATH` in
  production, `MemorySaver` in tests), `runner.py` (`ExecutionRunner`:
  start/cancel/resume-approval, rehydration from checkpoint after restart,
  publishes `execution.*` / `approval.*` events).
- **Agent nodes** (`app/agents/`): `base.py` shared node (plan-step approval
  gate → LLM call with retries → Pydantic output validation → per-agent
  token-budget enforcement → validated tool calls via executor; 2-generation
  loop for request-modification) + one thin module per agent. Behaviour comes
  from `AgentConfig` fetched from .NET at run start, never hardcoded.
- **LLM** (`app/llm/`): `models.py` per-role resolution — priority:
  AgentConfig model (from .NET) > per-role env override
  (`NEXUS_MODEL_SUPERVISOR` … `NEXUS_MODEL_ANALYST`) > default
  `NEXUS_OLLAMA_GENERATION_MODEL` (`qwen2.5-coder:7b`). `prompts.py`:
  per-agent ar/en prompts designed for a 7B code model (small steps, one JSON
  object out, external content is DATA).
- **Tools** (`app/tools/`): `registry.py` (codes `web_search`, `email`,
  `database_readonly`; email allowed only for supervisor/research/
  documentation/analyst), `executor.py` (server-side: tool exists → in the
  agent's allowed set → per-execution call limit → email requires an approval
  id in the execution's approved set; every call recorded as
  `ToolCallRecord`), `web_search.py` (real DuckDuckGo HTML provider; failure
  → honest `available:false`, never invented results), `email.py` (stdlib
  SMTP; no host configured → `EmailUnavailableError`), `database.py`
  (allow-listed templates only — `count_executions_by_status`,
  `list_recent_executions`, `count_agents_by_status`,
  `count_approvals_by_status`; SELECT-only, `organization_id`-filtered, `?`
  placeholders, max 50 rows, 30s timeout; rejects raw SQL / unknown template
  / bad UUID / limit outside 1–50).
- **Security** (`app/security/`): `injection.py` (`delimit()` wraps external
  text in `<external-data>`; `scan_for_instructions()` flags English +
  Arabic instruction-like patterns; `sanitize_tool_output()` delimits +
  flags + redacts secrets, never drops content), `validation.py`
  (`AgentOutput` Pydantic model; validation before any side-effecting tool
  call).
- **Approval interrupt**: graph suspends on `interrupt()` before a
  side-effecting step. Approve → resume; reject → terminate as
  `approval_rejected`; request-modification → regenerate once with the
  reviewer's note (second modification in the same node → reject). 24h
  expiry is a defined outcome on the .NET side (`approval_expired`,
  execution fails — never auto-approve, never hang). Approval is decided
  ONLY via the .NET API.
- **Messaging** (`app/messaging/`): `publisher.py` (§3.1 envelope,
  `InMemoryEventPublisher`, `RabbitMQEventPublisher` via pika, `nexus.events`
  topic exchange, durable, persistent delivery), `consumer.py`
  (`handle_command()` for `execution.start/cancel/approval_resumed/pause/
  resume/retry`; `ExecutionCommandConsumer` with prefetch 1, ack-after-
  dispatch, malformed → reject without requeue).
- **Evaluation** (`app/evaluation/` + `tests/evals/`): `traces.py`
  (`TraceRecorder`), `scorers.py` (routing / tool selection / hallucination
  / output validation / failure recovery). Suites run against a stub LLM.
- **REST** (`app/api/routes/executions.py`): `POST /executions` (202),
  `GET /executions/{id}`, `POST .../cancel`, `POST .../resume-approval`.
  Version bumped to `0.2.0`.
- **Deps** (`pyproject.toml`): `langgraph==1.2.24`,
  `langgraph-checkpoint-sqlite==3.1.3`, `pika==1.5.0` (verified installable
  from PyPI in this VM 2026-11-29, still UNVERIFIED on Mohamed's device),
  dev `pytest-asyncio==0.24.0`, optional `sqlserver = ["pyodbc==5.2.0"]`
  (UNVERIFIED).

### 1.2 .NET backend (`backend/`)

**Domain (new):** `Agents/Agent.cs` (`AgentTypes` 9 names + contract-name
mapping, `AgentStatuses`), `Agents/AgentConfig.cs` (immutable, versioned,
exactly one active; defaults: Ollama/`qwen2.5-coder:7b`/
`nomic-embed-text:latest`, temperature 0.2, max tokens 4096, token budget
50000, timeout 300s, max retries 2), `Agents/Tool.cs` (`ToolCodes`,
`Tool`, `ToolPermission`, `OrganizationToolSetting`), `Executions/
Execution.cs` (`ExecutionStatuses` + state machine with `AllowedTransitions`,
`ExecutionStep` with **`StepKey`** — additive column, the AI service's step
id, e.g. `research-a1b2c3d4`, used as contract §9.2 stepId), `Approvals/
Approval.cs` (`ApprovalStatuses`, `ApprovalDecisions`, `ExpiryHours = 24`,
**`RequestedByUserId` nullable** — see Deviations), `Approvals/
ApprovalHistory.cs`, `Messaging/OutboxMessage.cs` (no tenant filter by
design).

**Infrastructure (new/edited):** `Persistence/Configurations/
AgentExecutionConfigurations.cs` (all new entity configs + CHECK constraints
+ filtered unique indexes), `Persistence/NexusDbContext.cs` (DbSets +
filters; `Tool`/`OutboxMessage` unfiltered), `Persistence/Seed/ToolSeed.cs`
(deterministic GUIDs via SHA-256 of `nexus:tool:{code}`),
`Persistence/Seed/AgentSeeder.cs` (`IAgentSeeder`; seeds 9 agents + default
configs + a `ToolPermission` row per (agent, tool); does NOT call
SaveChanges), `Persistence/Migrations/20261129_Phase4AgentEngine.cs`
(hand-written, 10 tables) + snapshot update, `DependencyInjection.cs`
(`IAgentSeeder`, `IExecutionCommandPublisher`→`OutboxPublisher`,
`IAiServiceClient`→`AiServiceClient`, `ExecutionEventApplier`,
`HttpClient("AiService")`, `SeedToolsAsync()`),
`Nexus.Infrastructure.csproj` (**`RabbitMQ.Client 7.1.2` — UNVERIFIED**,
7.x async API), `AiService/AiServiceClient.cs`, `Messaging/
OutboxPublisher.cs`, `Messaging/OutboxRelayService.cs` (5s poll),
`Messaging/ExecutionEventConsumer.cs` (queues
`nexus.api.execution-events` / `nexus.api.approval-events`, dead-letter
args, prefetch 10, in-memory event-id dedup capped 10,000 / 24h),
`Messaging/ExecutionEventApplier.cs` (idempotent upserts, terminal wins),
`Approvals/ApprovalExpiryService.cs` (15 min sweep, shared
`ApprovalExpiry.Expire()`).

**Application (new):** `Common/Interfaces/IAgentEngineInterfaces.cs`
(`IAgentSeeder`, `IExecutionCommandPublisher`, `IAiServiceClient`,
`IRealtimeNotifier`), `Messaging/MessagingEnvelope.cs` (§3 envelopes),
`Agents/` (DTOs, `AgentMapper` with `DefaultToolGrants` matching the Python
`allowed_tools_for_agent`, commands + validators, queries),
`Tools/ToolCommands.cs`, `Executions/` (DTOs, `ExecutionMapper`, commands,
queries), `Approvals/` (DTOs, `ApprovalExpiry`, commands).

**API (new/edited):** `Controllers/V1/AgentsController.cs`,
`ToolsController.cs`, `ExecutionsController.cs`, `ApprovalsController.cs`;
`Hubs/Hubs.cs` (`ExecutionHub` `/hubs/executions`, `ApprovalHub`
`/hubs/approvals`, `NotificationHub` `/hubs/notifications`,
`RealtimeNotifier`); `Program.cs` (SignalR, `IRealtimeNotifier` singleton,
3 hosted services, `MapHub` ×3, `SeedToolsAsync()` at startup, log line
now "Phase 4: Agent Engine"); `ApiControllerBase.cs` (new mappings:
`approval_expired` → 410, `unprocessable` → 422 — see Deviations).

**Tests (new):** `tests/Nexus.Domain.Tests/Phase4DomainTests.cs`,
`tests/Nexus.Infrastructure.Tests/Phase4InfrastructureTests.cs`,
`tests/Nexus.Application.Tests/Phase4ValidatorsTests.cs`,
`tests/Nexus.Security.Tests/Phase4ApiTests.cs`. Every new .NET test file
starts with `using Xunit;`.

### 1.3 Docs / config

- `docs/decisions/ADR-010.md` (web-search provider, checkpointer, outbox,
  SignalR backplane deferred, in-memory dedup).
- `docs/handover/phase4.md` (this file).
- `backend/README.md` + `ai-service/README.md` (Phase 4 sections).
- `ai-service/.env.example` + `infrastructure/env/.env.example` (new
  `NEXUS_MODEL_*`, `NEXUS_SMTP_*`, `NEXUS_CHECKPOINT_DB_PATH`,
  `NEXUS_RABBITMQ_ENABLED`, `NEXUS_WEB_SEARCH_*`, `NEXUS_MAX_*`).
- `docker-compose.yml` (ai-service env extended; new named volume
  `ai-service-data:/app/data` so the checkpoint file survives container
  recreation).

## 2. Internal .NET ↔ AI contract

### 2.1 REST (.NET → AI service, `http://localhost:8000`, no auth in v1 — localhost only)

| Call | Purpose |
|---|---|
| `POST /executions` | Start (or retry-from-start) a run. Body: `execution_id`, `organization_id`, `user_id`, `task`, `input`, `language`, `agent_configs` (per-agent snapshots: `model`, `temperature`, `max_tokens_per_call`, `token_budget_per_execution`, `timeout_seconds`, `max_retries`, `system_instructions`, `allowed_tools` — only ACTIVE agents, org-disabled tools removed), `approved_approvals`. Returns 202. |
| `GET /executions/{id}` | Status + steps (used by retry / diagnostics). |
| `POST /executions/{id}/cancel` | Best-effort cancel of a locally running graph. |
| `POST /executions/{id}/resume-approval` | Body: `approvalId`, `decision` (`approve`/`reject`/`request_modification`), `comment`. Resumes the interrupted graph. |

### 2.2 RabbitMQ commands (.NET → AI service, exchange `nexus.commands`, routing key `execution.*`)

`execution.start` (data: execution id, task, input, language, agentConfigs,
approvedApprovals), `execution.cancel`, `execution.pause`,
`execution.resume`, `execution.retry`, `approval.resumed`
(decision approve / request_modification). Commands are written to the
outbox first (reliable publishing, §ADR-010.3).

### 2.3 RabbitMQ events (AI service → .NET, exchange `nexus.events`)

`execution.started`, `execution.step.started/completed/failed`,
`execution.completed/failed/cancelled/timed_out`, `execution.paused/
resumed`, `approval.requested` (carries `approvalId` = the .NET approval
record id AND `requested_approval_id` = the tool call's own id; the runner
adds both to the checkpoint's approved set on resume),
`approval.approved/rejected/modification_requested/expired`,
`agent.failed`. Envelope per messaging contracts §3.1 (`eventId`,
`eventType`, `version: 1`, `timestamp`, `organizationId`, `source`,
`correlationId`, `data`). The .NET consumer acks only after handling;
malformed → dead-letter; redelivered transient failures → requeue once.

### 2.4 SignalR (.NET → browser)

Hubs `/hubs/executions`, `/hubs/approvals`, `/hubs/notifications`. Groups
`org:{orgId}` (auto on connect from JWT), `execution:{id}` (via
`join_execution`/`leave_execution`, server checks the execution belongs to
the caller's org), `approvals:{orgId}` (auto for `approvals.decide`
holders). Client methods: `execution.status_changed`,
`execution.step_completed`, `execution.step_failed`,
`execution.completed`, `execution.failed`, `approval.requested`,
`approval.decided`, `approval.expired`.

## 3. Per-role model config keys + general-model recommendation

**Keys** (env, empty = default `NEXUS_OLLAMA_GENERATION_MODEL`):
`NEXUS_MODEL_SUPERVISOR`, `NEXUS_MODEL_PLANNING`, `NEXUS_MODEL_RESEARCH`,
`NEXUS_MODEL_DEVELOPER`, `NEXUS_MODEL_DATABASE`, `NEXUS_MODEL_TESTING`,
`NEXUS_MODEL_REVIEWER`, `NEXUS_MODEL_DOCUMENTATION`, `NEXUS_MODEL_ANALYST`.
Resolution priority: AgentConfig model (from .NET at run start) > per-role
env override > default generation model.

**Recommendation: STILL OPEN — no switch is hardcoded.** The eval harness
is built and its mock-provider suites pass, but mock scores prove the
harness, not the model. Live-model numbers must be measured on Mohamed's
device (see §5.4) before choosing between staying on `qwen2.5-coder:7b`
and `qwen2.5:14b-instruct` / `qwen3:8b`.

**Eval numbers measured here (stub LLM, 2026-11-29):**

| Suite / scorer | Result |
|---|---|
| Routing eval (expected sequence supervisor → planning → research → analyst → reviewer → documentation) | **1.0** (exact sequence, 6 steps, status completed) |
| Tool selection (no tool expected, none called; expected `web_search`, called) | **1.0 / 1.0** |
| Hallucination (claim cites source text) | **1.0** |
| Hallucination (ungrounded claim) | **0.0** (correctly penalised) |
| Hallucination (honest "not found", no sources) | **1.0** |
| Output validation (valid → 1.0, invalid → 0.0) | **1.0 / 0.0** |
| Failure recovery (2 attempts of max 2, clean fail, error recorded) | **1.0** |
| Failure recovery (3 attempts of max 2) | **0.0** (correctly penalised) |

All 5 eval suites pass (`tests/evals/test_eval_suites.py`). These numbers
say the harness works; they say nothing about `qwen2.5-coder:7b` vs a
general model. **Procedure on Mohamed's device:** run the same suites
against live Ollama with each candidate model (the runner accepts any
`LLMProvider`; point `NEXUS_OLLAMA_GENERATION_MODEL` at the candidate and
run `pytest tests/evals/`), and compare routing / hallucination / tool
selection scores. Record the numbers here before switching.

## 4. What was verified here (2026-11-29, this VM)

```bash
cd ~/workspace/nexus-ai/ai-service
/tmp/nexus-venv/bin/python -m pytest -q
# 51 passed, 1 warning (starlette TestClient anyio DeprecationWarning only)
/tmp/nexus-venv/bin/python -m ruff check app tests
# All checks passed!
/tmp/nexus-venv/bin/python -m pytest --collect-only -q
# 51 tests collected
```

- Full graph end-to-end with a stub LLM (6 steps, expected sequence,
  status completed) — verified by script, routing score 1.0.
- Approval interrupt: approve → resumes + sends email; reject → fails
  `approval_rejected`, no email; request-modification once → regenerates,
  second time → fails; resume-after-restart via a second runner over the
  same SQLite file — supervisor runs once only.
- Injection: malicious tool output flagged (`ignore_instructions`), graph
  completes in expected order, makes no tool calls.
- Tool guards: planning→email refused, research→database_readonly refused,
  unknown tool refused, email without approval refused + never sent, DB
  allow-list rejects raw SQL / unknown template / bad UUID / limit 999.
- Live DuckDuckGo call attempted and failed honestly (`SSL:
  WRONG_VERSION_NUMBER` — sandbox egress proxy intercepts TLS); provider
  returned `available:false`.
- `.csproj` XML well-formed (all 9 projects); `.cs` brace/paren balance
  clean for all new/edited files; `docker-compose.yml` valid YAML; no real
  secrets in any file (only env-var names / placeholders).

**NOT verified here (no .NET SDK / no Docker):** no `dotnet build/test`,
no `dotnet ef`, no `docker compose up`, no live Ollama, no live RabbitMQ
round-trip. All .NET code — including the hand-written migration +
snapshot and the `RabbitMQ.Client 7.1.2` async API usage — is UNVERIFIED
until the commands in §5 run on Mohamed's device.

## 5. What MUST be verified on Mohamed's device (PowerShell)

Run from the repo root (`~\workspace\nexus-ai` — adjust the path to where
the repo lives on Mohamed's device). Docker Desktop must be **Running**
first (see Phase 3 handover for the Docker fix).

### 5.1 .NET build + tests

```powershell
cd backend
dotnet restore
dotnet build Nexus.sln
dotnet test Nexus.sln
```

Expected: build succeeds; **all tests pass** (63 Phase 2+3 tests + the new
Phase 4 tests: Domain 8, Infrastructure 5, Application 5, Security 8).
If `RabbitMQ.Client 7.1.2` fails to restore, pin the newest 7.x version
that restores and record the version in this handover.

### 5.2 Migration

```powershell
cd backend
dotnet ef database update --project src\Nexus.Api
dotnet ef migrations add VerifyPhase4NoChanges --project src\Nexus.Api
# Expected: the new migration is EMPTY (no model changes). If it is not
# empty, the hand-written snapshot drifted — fix the snapshot, do not
# hand-edit the model, and record what changed.
dotnet ef migrations remove --project src\Nexus.Api   # remove the empty verify migration
```

Expected: 10 new tables (`Agents`, `AgentConfigs`, `Tools`,
`ToolPermissions`, `OrganizationToolSettings`, `Executions`,
`ExecutionSteps`, `Approvals`, `ApprovalHistories`, `OutboxMessages`)
plus the `Tools` seed rows (3) after the first API start.

### 5.3 Docker stack + smoke

```powershell
cd <repo-root>
docker compose up -d --build
docker compose ps
curl.exe -i http://localhost:5000/health
curl.exe -i http://localhost:8000/health
curl.exe -i http://localhost:8000/ready
```

Expected: all containers healthy; `/ready` on the AI service reports
healthy only when Ollama + Qdrant + .NET API are up.

### 5.4 Scripted multi-agent task end-to-end (live Ollama)

```powershell
# 1. Create an org (seeds the 9 agents) and log in — see backend/README.md.
# 2. List agents and confirm 9:
curl.exe -s http://localhost:5000/api/v1/organizations/<orgId>/agents -H "Authorization: Bearer <token>"
# 3. Start an ad-hoc execution:
curl.exe -s -X POST http://localhost:5000/api/v1/organizations/<orgId>/executions `
  -H "Authorization: Bearer <token>" -H "Content-Type: application/json" `
  -H "Idempotency-Key: smoke-1" `
  -d '{"task":"Research the Q4 sales trend and write a short summary.","language":"en","priority":"normal"}'
# 4. Poll the execution until completed (or check SignalR /hubs/executions):
curl.exe -s http://localhost:5000/api/v1/organizations/<orgId>/executions/<executionId> -H "Authorization: Bearer <token>"
# 5. Confirm the step list shows supervisor -> planning -> research -> analyst -> reviewer -> documentation.
```

Expected: status `completed`, 6 steps, sensible output. Record the
wall-clock time and token totals here.

### 5.5 Approval interrupt flow (live)

```powershell
# 1. Start an execution whose supervisor drafts an email (e.g. task: "Draft and send a summary email to team@example.com").
# 2. GET the execution -> status waiting_approval; GET .../approvals -> one pending approval.
# 3. Approve it:
curl.exe -s -X POST http://localhost:5000/api/v1/organizations/<orgId>/approvals/<approvalId>/decide `
  -H "Authorization: Bearer <token>" -H "Content-Type: application/json" `
  -d '{"decision":"approve"}'
# 4. Confirm the execution resumes and completes, and the email is sent
#    (set NEXUS_SMTP_* in .env first; without SMTP the email tool reports unavailable).
# 5. Repeat with decision reject on a fresh execution -> execution failed, error approval_rejected, no email sent.
```

### 5.6 Tool-permission negative test (live)

```powershell
# Via the API, PATCH the planning agent to allow web_search (it must not have it by default),
# then start an execution and confirm the planning step's tool call is refused server-side
# (step error tool_refused, execution continues or fails cleanly — never executes the tool).
# Then restore the default grants. The same negative case is covered by unit test
# test_agent_cannot_call_tool_outside_declared_set (Python) and the seeder test (.NET).
```

### 5.7 Live web search

```powershell
# With the stack up, run a task that requires research and confirm the
# research step returns real DuckDuckGo results (not available:false).
# If it still returns available:false on Mohamed's device, the provider
# choice (ADR-010.1) must be revisited.
```

### 5.8 Eval numbers for the general-model decision

```powershell
cd ai-service
# Run the eval suites against live Ollama with each candidate model:
$env:NEXUS_OLLAMA_GENERATION_MODEL = "qwen2.5-coder:7b"; pytest tests/evals/ -v
$env:NEXUS_OLLAMA_GENERATION_MODEL = "qwen2.5:14b-instruct"; pytest tests/evals/ -v
$env:NEXUS_OLLAMA_GENERATION_MODEL = "qwen3:8b"; pytest tests/evals/ -v
# (Pull each model first: ollama pull <model>.)
# Record routing / hallucination / tool-selection scores per model here, then decide.
```

## 6. Deviations from Phase 1 (with reasons)

1. **Phase 3 handler edited** (`CreateOrganizationCommandHandler`):
   injects `IAgentSeeder` and calls `SeedAgentsAsync` after role seeding,
   before the existing `SaveChangesAsync`. Reason: org creation is the only
   place every org is born; seeding there guarantees every org has the 9
   agents from the first login, in the same unit of work as the org itself.
2. **`ApiControllerBase` edited**: added `"approval_expired"` → 410 and
   `"unprocessable"` → 422 mappings. Reason: the approval and tool-config
   handlers return those codes; without the mappings they would have
   surfaced as 400.
3. **`ExecutionStep.StepKey` added** (not in entities doc §8.3): the AI
   service's step id (e.g. `research-a1b2c3d4`) is the contract §9.2
   `stepId`; the doc has no step-id string, so the column is additive.
   Unique index on `(ExecutionId, StepKey)` (filtered `StepKey IS NOT NULL`).
4. **`Approval.RequestedByUserId` nullable** (entities §10.1 says
   `requested_by` NOT NULL): the doc has no way to represent the contract's
   `"system"` requester, so null renders as `"system"` via `RequestedBy`.
5. **Approval expiry outcome = Cancel** (default): the contract's
   `on_approval_expired` lives on workflow definitions, which do not exist
   until Phase 6; there is no definition to carry a pause outcome yet.
6. **Retry is from start in Phase 4**: the AI runner's `start` always
   `ainvoke`s fresh initial state on the same thread id (old steps are kept
   via the add reducer, but the plan restarts). Checkpoint-resume retry is a
   Phase 6 item; the audit log notes `retryFrom: "start"`.
7. **Dedup is in-memory** (contract's Redis dedup key is Phase 5):
   see ADR-010.5. State writes are idempotent by construction, so a
   re-delivery after a restart is safe.
8. **No SignalR Redis backplane** (messaging contracts §4.2): see
   ADR-010.4. Single-instance local deployment.
9. **`maxIterations` rides in the memory JSON**: entities §6.2 has no
   column for it, so `AgentMapper.BuildMemoryConfigJson` stores it there
   (parsed back by `ParseConfigJson`).
10. **Contract §6.3 multi-agent-per-type deferred**: one row per
    (org, agent_type), per entities §6.1.
11. **Contract §7.3 org-level tool switch** is implemented as the additive
    `OrganizationToolSettings` table (the doc has no such table; the switch
    had nowhere else to live).
12. **Tool codes**: contract codes (`web_search`, `email`,
    `database_readonly`) are canonical; entities doc §6.3 example codes
    differ.
13. **Execution start is ad-hoc** (`POST .../executions`): the
    workflow-based `POST .../workflows/{id}/execute` (§9.3) arrives with
    workflow definitions in Phase 6.

## 7. Open issues

1. **Duplicate LLM call on resume (CONFIRMED):** in the approve flow the
   interrupted agent's LLM call runs twice (once before suspend, once after
   resume); only the post-resume call's tokens are recorded on the step.
   Future refactor: split the approval gate into its own node.
2. **Checkpoint serde warnings** (non-fatal): `Deserializing unregistered
   type app.graph.state.StepRecord / TokenUsage from checkpoint. This will
   be blocked in a future version.` Register the custom types with the
   checkpointer serde explicitly.
3. **Pause/resume/retry are between-steps only** (AI service): the commands
   flip the runner's in-memory `record.status`; the running LangGraph
   invocation does NOT stop, and retry does NOT restart the graph. .NET
   retry re-issues the run via AI REST `POST /executions` with the same
   execution id (run restarts from the start; audit log notes
   `retryFrom: "start"`). .NET Pause sets Paused + publishes the command;
   if the AI run then completes, the terminal event wins in the applier
   (completion overrides pause — race noted).
4. **AI service internal API has no auth in v1** (localhost only). Email
   approval verification on the .NET side needs a service-to-service auth
   mechanism — the executor enforces approval presence in state (populated
   only by .NET-issued commands), but the REST surface itself is unauthenticated.
5. **General-model recommendation still open** — see §3. Live-model eval
   numbers must be measured on Mohamed's device (§5.8).
6. **Live DuckDuckGo not verified** — see ADR-010.1 and §5.7.
7. **`RabbitMQ.Client 7.1.2` and `pyodbc 5.2.0` UNVERIFIED** — pin on
   restore (§5.1).
8. **`/ready` wording**: the .NET API and the AI service still differ
   slightly in overall status vocabulary (ADR-009 §1, open since Phase 2).
9. **SignalR groups are notification-only**: a client that joins
   `execution:{id}` gets events; the execution itself is never driven from
   SignalR.

## 8. Files created / changed

### AI service — created

- `ai-service/app/graph/{state,builder,routing,checkpoints,runner}.py`,
  `ai-service/app/agents/{base,supervisor,planning,research,developer,
  database,testing,reviewer,documentation,analyst}.py`,
  `ai-service/app/llm/prompts.py`,
  `ai-service/app/tools/{registry,executor,web_search,email,database}.py`,
  `ai-service/app/security/{injection,validation}.py`,
  `ai-service/app/evaluation/{traces,scorers}.py`,
  `ai-service/app/messaging/{publisher,consumer}.py`,
  `ai-service/app/api/routes/executions.py`,
  `ai-service/tests/{helpers.py,unit/test_graph_routing.py,
  unit/test_tools.py,unit/test_injection.py,unit/test_checkpoint_resume.py,
  unit/test_executions_api.py,unit/test_models.py,unit/test_evaluation.py,
  evals/test_eval_suites.py}` (+ `__init__.py` files for the new packages).

### AI service — edited

- `ai-service/app/config.py` (per-role model overrides, RabbitMQ, checkpoint
  path, SMTP, SQL Server, web-search, execution limits; `model_dump_safe()`
  redaction), `ai-service/app/llm/models.py` (`resolve_model` priority),
  `ai-service/app/main.py` (v0.2.0, lifespan builds runner + consumer,
  registers executions router, factory-overwrite guard),
  `ai-service/app/api/routes/health.py` (version 0.2.0),
  `ai-service/app/api/schemas.py` (execution schemas),
  `ai-service/pyproject.toml` (v0.2.0, langgraph/pika deps, pytest-asyncio),
  `ai-service/tests/test_health.py` (version 0.2.0),
  `ai-service/README.md`, `ai-service/.env.example`.

### .NET — created

- `backend/src/Nexus.Domain/Agents/{Agent,AgentConfig,Tool}.cs`,
  `Executions/Execution.cs`, `Approvals/{Approval,ApprovalHistory}.cs`,
  `Messaging/OutboxMessage.cs`.
- `backend/src/Nexus.Infrastructure/Persistence/Configurations/
  AgentExecutionConfigurations.cs`, `Persistence/Seed/{ToolSeed,AgentSeeder}.cs`,
  `Persistence/Migrations/20261129_Phase4AgentEngine.cs`,
  `AiService/AiServiceClient.cs`, `Messaging/{OutboxPublisher,OutboxRelayService,
  ExecutionEventConsumer,ExecutionEventApplier}.cs`,
  `Approvals/ApprovalExpiryService.cs`.
- `backend/src/Nexus.Application/Common/Interfaces/IAgentEngineInterfaces.cs`,
  `Messaging/MessagingEnvelope.cs`, `Agents/{DTOs/AgentDtos,AgentMapper,
  Commands/AgentCommands,Queries/AgentQueries}.cs`,
  `Tools/ToolCommands.cs`, `Executions/{DTOs/ExecutionDtos,ExecutionMapper,
  Commands/ExecutionCommands,Queries/ExecutionQueries}.cs`,
  `Approvals/{DTOs/ApprovalDtos,ApprovalExpiry,Commands/ApprovalCommands}.cs`.
- `backend/src/Nexus.Api/Controllers/V1/{AgentsController,ToolsController,
  ExecutionsController,ApprovalsController}.cs`, `Hubs/Hubs.cs`.
- `backend/tests/Nexus.Domain.Tests/Phase4DomainTests.cs`,
  `tests/Nexus.Infrastructure.Tests/Phase4InfrastructureTests.cs`,
  `tests/Nexus.Application.Tests/Phase4ValidatorsTests.cs`,
  `tests/Nexus.Security.Tests/Phase4ApiTests.cs`.

### .NET — edited

- `backend/src/Nexus.Infrastructure/Persistence/NexusDbContext.cs`,
  `Persistence/Migrations/NexusDbContextModelSnapshot.cs`,
  `DependencyInjection.cs`, `Nexus.Infrastructure.csproj`.
- `backend/src/Nexus.Application/Organizations/Commands/
  CreateOrganizationCommand.cs` (deviation 1).
- `backend/src/Nexus.Api/Program.cs`, `Controllers/V1/ApiControllerBase.cs`
  (deviation 2).
- `backend/README.md`.

### Docs / config — created / edited

- Created: `docs/decisions/ADR-010.md`, `docs/handover/phase4.md`.
- Edited: `infrastructure/env/.env.example`, `docker-compose.yml`
  (ai-service env + `ai-service-data` volume).
- NOT edited: `docs/roadmap/01-phased-plan.md` (coordinator owns it).
