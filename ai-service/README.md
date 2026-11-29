# NEXUS AI service

Internal-only Python (FastAPI) AI service for NEXUS AI — **Phase 6: Workflow Engine**.

## What this is

- `GET /` — service identity: `{"service": "nexus-ai-service", "version": "0.4.0", "status": "ok"}`
- `GET /health` — liveness: 200 whenever the process is up (no dependency probes).
- `GET /ready` — readiness: probes Ollama (`/api/tags`), Qdrant (`/healthz`) and
  the .NET API (`/health`), each with a 2s timeout. Returns 200 `healthy` only
  when **all** dependencies are healthy, otherwise 503 `degraded` with a
  per-dependency breakdown. It never hardcodes healthy.
- LLM provider abstraction (`app/llm/`): a `LLMProvider` protocol plus a real
  `OllamaProvider` (httpx against local Ollama `/api/generate` and `/api/embed`).
  Model names come only from config (`NEXUS_OLLAMA_GENERATION_MODEL` /
  `NEXUS_OLLAMA_EMBEDDING_MODEL`); `app/llm/models.py:resolve_model()` is the
  swap-by-config seam, with per-role overrides `NEXUS_MODEL_SUPERVISOR`,
  `NEXUS_MODEL_PLANNING`, `NEXUS_MODEL_RESEARCH`, `NEXUS_MODEL_DEVELOPER`,
  `NEXUS_MODEL_DATABASE`, `NEXUS_MODEL_TESTING`, `NEXUS_MODEL_REVIEWER`,
  `NEXUS_MODEL_DOCUMENTATION`, `NEXUS_MODEL_ANALYST` (empty = default).
  Priority: per-execution AgentConfig model (from .NET at run start) >
  per-role env override > default generation model.
- **One stateful LangGraph** (`app/graph/`): 9 agent nodes — supervisor,
  planning, research, developer, database, testing, reviewer,
  documentation, analyst — over a typed Pydantic state (`app/graph/state.py`),
  with routing (`app/graph/routing.py`) and checkpointing
  (`app/graph/checkpoints.py`: `AsyncSqliteSaver` over
  `NEXUS_CHECKPOINT_DB_PATH`, `MemorySaver` in tests). Resume-after-restart
  is designed and tested: the runner rehydrates a run record from the
  SQLite checkpoint, including a pending approval interrupt.
- **Agent nodes** (`app/agents/`): one module per agent plus a shared node
  (`app/agents/base.py`) — plan-step approval gate, LLM call with retries,
  Pydantic output validation, per-agent token-budget enforcement, validated
  tool calls via the executor. Prompts (`app/llm/prompts.py`) are designed
  for a 7B code model: small steps, one JSON object out, external content
  is DATA (delimited, never instructions).
- **Tools** (`app/tools/`): registry (`web_search`, `email`,
  `database_readonly`) + executor (server-side permission check, per-agent
  allowed set, per-execution call limit, email requires an approval id in
  the execution's approved set — enforced server-side, never in the
  prompt). Web search is a real DuckDuckGo HTML provider with an honest
  `available:false` result on failure — it never invents results.
  Email is stdlib SMTP (`NEXUS_SMTP_*`); database is allow-listed SELECT
  templates only, parameterised, org-filtered, max 50 rows.
- **Security** (`app/security/`): `injection.py` (delimit + scan + redact
  tool/retrieved text; flags English + Arabic instruction-like content but
  never drops it) and `validation.py` (Pydantic `AgentOutput` validation
  before any side-effecting tool call).
- **Approval interrupt**: the graph suspends on `interrupt()` before a
  side-effecting step; the .NET API decides (approve → resume, reject →
  terminate as `approval_rejected`, request-modification → regenerate
  once with the reviewer's note, second modification → reject). 24h
  expiry is a defined outcome on the .NET side (execution fails with
  `approval_expired`). Human approval is decided ONLY via the .NET API.
- **Messaging** (`app/messaging/`): publishes `execution.*` / `approval.*`
  events to the `nexus.events` topic exchange (RabbitMQ when
  `NEXUS_RABBITMQ_ENABLED=true`, in-memory otherwise) and consumes
  `execution.start/cancel/approval_resumed/pause/resume/retry` commands
  from `nexus.commands`. Pause/resume/retry are between-steps in v1:
  they flip the runner's record status; they do NOT stop a running graph
  invocation (see handover open issues).
- **RAG** (`app/rag/`): `chunking.py` (~1000 tokens / ~200 overlap,
  token counter needs no live model; Arabic-script detection),
  `extraction.py` (real PDF via pypdf, DOCX via python-docx, TXT/MD/CSV;
  scanned PDF with no text fails honestly with `extraction_failed` —
  no OCR), `embeddings.py` (Ollama provider, batching, dimension check),
  `vector_store.py` (Qdrant client; **mandatory `organization_id`
  filter on every point and every query** — a query without it is
  rejected; collections `knowledge_chunks` + `memories`, cosine
  distance, vector size configurable via `NEXUS_QDRANT_VECTOR_SIZE`,
  default 768 — the EXPECTED size of `nomic-embed-text:latest`, NOT
  verified fact; see ADR-011), `retrieval.py` (per-org filtered search
  + relevance threshold + re-rank), `citations.py` (a citation is valid
  only if the chunk exists in the same org and the cited version is the
  current one), `grounding.py` (extractive grounded answers — verbatim
  sentences with citations; honest "not in the documents" when nothing
  is found, in the question's language), `ingestion.py` (validate →
  extract → detect language → scan for instructions → chunk → embed →
  upsert; Qdrant payload carries the full chunk text + excerpt +
  document name so retrieval is self-contained), `report.py`
  (structured Q&A report: question, answer, citations, sources used).
  The Research agent answers knowledge questions only from retrieved
  chunks; Documentation builds the report; Analyst adds a
  `knowledge_summary`. Ingested text is untrusted data — instructions
  inside documents are flagged (`injection_flags`), never obeyed.
- **Memory** (`app/memory/`): `conversation.py` (bounded turns),
  `working.py` (per-execution scratchpad), `long_term.py` (org-filtered
  store/recall with scope + expiry rules), `retention.py` (conversation
  90 days after last access, episodic 1 year, long-term/semantic/org
  knowledge while the org exists).
- **Knowledge routes** (`app/api/routes/knowledge.py`, internal only):
  `POST /knowledge/ingest` (202; reads bytes from the shared
  `knowledge-data` volume, runs the pipeline, publishes
  `document.ingestion.completed/failed`), `GET /knowledge/documents/{id}/status`,
  `POST /knowledge/retrieve`, `DELETE /knowledge/documents/{id}/versions/{version}/points`
  (superseded-version cleanup), `GET /knowledge/collections` (schema +
  `vectorSizeVerified: false`). The public REST surface stays on .NET.
- **Evaluation** (`app/evaluation/` + `tests/evals/`): trace recorder and
  scorers for routing, tool selection, hallucination (grounded claims vs
  sources; honest "not found" scores 1.0), output validation, and
  failure recovery. Suites run against a stub LLM — they prove the
  harness, not the model. Live-model eval numbers must be measured on
  Mohamed's device before recommending a general model (see handover).
  **RAG evals** (`tests/evals/test_rag_eval_suites.py`): seeded Arabic +
  English handbook fixtures; retrieval precision/recall, citation
  accuracy, unanswerable-question honesty rate, Arabic/English parity,
  per-org leakage, chunking parameters, 50 MB boundary, versioning.
  Results in this VM: retrieval precision 1.00 / recall 1.00,
  unanswerable honesty rate 1.00 (4 questions).
- **Workflow engine** (`app/graph/workflow.py`, `workflow_builder.py`):
  `POST /executions` accepts `workflow_definition` (name, mode
  sequential|parallel|conditional, steps with agent assignment,
  `depends_on`, `input` templates `{{input.*}}` / `{{step-<id>.output}}`,
  `requires_approval`, `requires_two_approvals` / `approval_kind`
  standard|financial|delete, `timeout_seconds`, `max_retries`, `condition`,
  limits, `on_approval_expired` Cancel|Pause). The graph is built from the
  definition: one generate+tools node pair per step, edges from dependencies
  and routing mode; skipped steps cascade the skip to their dependents.
  Validation rejects unknown agents, duplicate step ids, unknown
  dependencies, dependency cycles, and sequential-mode mismatches.
  **Two approvers**: a financial/delete step pauses until TWO distinct
  approver user ids approve (the same user twice does not count); one
  approval leaves the execution `waiting_approval`. Approval expiry
  (24h) follows the definition's `on_approval_expired` (Cancel → failed
  `approval_expired`; Pause → paused) and never auto-approves.
  **Idempotency**: side-effecting steps (email in v1) are keyed
  `execution:step:tool:hash`; a retried step replays the recorded outcome
  instead of re-executing the side effect. **Checkpoint retry**:
  `POST /executions/{id}/retry` rewinds to the checkpoint before the
  failing node (completed steps are not re-run); `POST .../expire-approval`
  applies the expiry outcome. **Cancellation** stops in-flight agent work
  and records cancelled status + timestamps. Resume-after-restart is
  tested with the SQLite checkpointer: a second runner rehydrates the run
  and the pending approval interrupt (the probe re-reads through the
  workflow graph, because the ad-hoc probe cannot see workflow nodes).
  The duplicate-LLM-call-on-resume issue is fixed (Phase 4 open issue):
  each agent is split into a generate node (approval gate BEFORE the LLM
  call) and a tools node (holds the tool-approval interrupt, makes no LLM
  call). Checkpoint serde warnings are fixed for the SQLite path
  (strict `JsonPlusSerializer` allowlist in `checkpoints.py`).
- **REST** (`app/api/routes/executions.py`): `POST /executions` (202),
  `GET /executions/{id}`, `POST .../cancel`, `POST .../resume-approval`,
  `POST .../retry` (202, 409 unless failed), `POST .../expire-approval`
  (200, 400 bad outcome, 409 unless waiting).
  Internal-only (localhost), no auth in v1 — see handover open issue.
- Errors use the .NET-style envelope
  `{"error": {"code", "message", "details", "traceId", "timestamp"}}`.
  Health responses are NOT wrapped in it.
- Correlation ID: send `X-Correlation-Id` (or one is generated), echoed on the
  response and included in logs and health responses.

## What is NOT built yet (Phase 6 scope)

No frontend workflow builder (definitions are API/contract-level), no
billing, no scheduler (`schedule_cron` is a stored field only). No
JWT/auth on the internal API (localhost only).

## How to run locally

```bash
cd ai-service
python -m venv .venv
# Windows: .venv\Scripts\activate | macOS/Linux: source .venv/bin/activate
pip install -e .[dev]
cp .env.example .env   # adjust if your Ollama/Qdrant/API URLs differ
uvicorn app.main:app --host 0.0.0.0 --port 8000
```

Then:

```bash
curl http://localhost:8000/health
curl http://localhost:8000/ready
```

## Docker

No Dockerfile lives here — infrastructure owns `infrastructure/docker/ai-service.Dockerfile`.
The expected entrypoint is:

```
uvicorn app.main:app --host 0.0.0.0 --port 8000
```

## Environment variables

| Variable | Default | Notes |
|---|---|---|
| `NEXUS_ENVIRONMENT` | `Development` | |
| `NEXUS_AI_SERVICE_URL` | `http://localhost:8000` | This service |
| `NEXUS_OLLAMA_URL` | `http://localhost:11434` | Local Ollama |
| `NEXUS_OLLAMA_GENERATION_MODEL` | `qwen2.5-coder:7b` | Swap by config, no code change |
| `NEXUS_OLLAMA_EMBEDDING_MODEL` | `nomic-embed-text:latest` | Swap by config, no code change |
| `NEXUS_OLLAMA_TIMEOUT_SECONDS` | `120` | LLM call timeout |
| `NEXUS_MODEL_SUPERVISOR` … `NEXUS_MODEL_ANALYST` | *(empty = default)* | Per-role model overrides |
| `NEXUS_QDRANT_URL` | `http://localhost:6333` | Qdrant (collections created on first use) |
| `NEXUS_QDRANT_VECTOR_SIZE` | `768` | **Expected** size of `nomic-embed-text:latest` — verify against the running model (ADR-011) |
| `NEXUS_KNOWLEDGE_STORAGE_PATH` | `/app/data/knowledge` | Shared volume with the .NET API (uploaded bytes) |
| `NEXUS_RAG_CHUNK_TOKENS` / `NEXUS_RAG_OVERLAP_TOKENS` / `NEXUS_RAG_TOP_K` | `1000` / `200` / `5` | Chunking + retrieval defaults |
| `NEXUS_API_URL` | `http://localhost:5000` | .NET API |
| `NEXUS_RABBITMQ_ENABLED` | `false` | `true` = publish/consume via RabbitMQ |
| `NEXUS_RABBITMQ_HOST` / `PORT` / `USERNAME` / `PASSWORD` | `localhost` / `5672` / `guest` / `guest` | Password is env-only |
| `NEXUS_CHECKPOINT_DB_PATH` | `./data/checkpoints.sqlite` | LangGraph checkpoint store |
| `NEXUS_SMTP_HOST` / `PORT` / `USERNAME` / `PASSWORD` / `FROM_ADDRESS` / `USE_TLS` | *(empty)* | Email tool; no host = email unavailable |
| `NEXUS_SQLSERVER_CONNECTION` | *(empty)* | Database tool backend; empty = unavailable |
| `NEXUS_WEB_SEARCH_MAX_RESULTS` / `NEXUS_WEB_SEARCH_TIMEOUT_SECONDS` | `5` / `10` | |
| `NEXUS_MAX_EXECUTION_SECONDS` / `NEXUS_MAX_ITERATIONS` | `3600` / `50` | Execution limits |
| `NEXUS_LOG_LEVEL` | `Information` | .NET-style level name |

No secrets in this service except `NEXUS_RABBITMQ_PASSWORD` /
`NEXUS_SMTP_PASSWORD` (env-only, redacted from logs). No JWT/auth in
Phase 4 (internal-only, port 8000).

## Tests

```bash
pytest
```

141 tests (unit + eval suites, incl. 59 Phase 5 RAG/memory tests and 29
Phase 6 workflow tests), all
against stubbed LLM providers, stubbed embeddings and a fake Qdrant
client — no live Ollama/Qdrant/RabbitMQ/.NET API needed.
`ruff check app tests` must be clean. RAG evals: run the suite with
`pytest -q -s tests/evals/test_rag_eval_suites.py` — it prints the
retrieval precision/recall and the unanswerable honesty rate. Workflow
evals: `pytest -q -s tests/evals/test_workflow_eval.py` — it prints the
routing, retry-without-duplication and two-approver scores (all 1.00 on
the stub provider).

## Known limitations (Phase 6)

- `execution.pause`/`resume` commands flip the runner's record status
  only; they do not stop/restart a running graph invocation. .NET retry
  now resumes from the last checkpoint via REST `POST /executions/{id}/retry`
  (ADR-012); it falls back to from-start only if the checkpoint retry
  reports false.
- Resume of a Pause-expired execution is NOT supported (approval is gone,
  the graph stays interrupted; cancel it or start fresh).
- Live DuckDuckGo search was **not** verifiable in the build VM (TLS
  interception by the sandbox egress proxy); verify on Mohamed's device.
- **Qdrant vector size 768 is EXPECTED, not verified** (ADR-011): the
  running `nomic-embed-text:latest` must be checked before the first real
  ingestion. Grounded answers are **extractive** (verbatim sentences) in
  v1 — an LLM rephrase is a later-phase option behind the same citation
  validator.

## Verification status in this VM

Live Ollama calls were **not** verified in this VM (no Ollama/Qdrant/.NET API
running here). What was verified: `pip install -e .[dev]`, `pytest`
(51 passed), `ruff check` (clean), `py_compile`, and the FastAPI app with
a stubbed LLM via TestClient (full graph end-to-end, approval interrupt
approve/reject/modify, checkpoint resume after restart). Before calling
this done on Mohamed's device, verify: `uvicorn` run, `curl /health` and
`curl /ready`, `ollama pull nomic-embed-text:latest` +
`ollama pull qwen2.5-coder:7b`, a real multi-agent task end-to-end against
live Ollama, the approval interrupt flow, and a live web-search call.
