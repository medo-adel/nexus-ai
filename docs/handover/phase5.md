# Phase 5 Handover — Memory / RAG (Company Knowledge Assistant)

> **Status:** Built 2026-11-29. Python verified in this VM (110 pytest
> passed, ruff clean, RAG evals on the seeded set). **.NET was NOT
> verified here — no .NET SDK and no Docker in this VM** (see §4/§5).
> Phase 5 only: no workflows, no frontend screens, no two-approver rule,
> no CI/CD, no production hardening (Phases 6–8).

## 1. What was built

### 1.1 AI service (Python, `ai-service/`, version 0.2.0 → **0.3.0**)

- **`app/rag/`** (new): `chunking.py` (~1000 tokens / ~200 overlap,
  token counter needs no live model; Arabic-script detection),
  `extraction.py` (real PDF via `pypdf==5.1.0`, DOCX via
  `python-docx==1.1.2`, TXT/MD/CSV; scanned PDF with no text fails
  honestly with `extraction_failed` — no OCR), `embeddings.py` (Ollama
  provider, batching 32, dimension check → `EmbeddingDimensionError`),
  `vector_store.py` (Qdrant client; **mandatory `organization_id`
  filter on every point and every query** — a query without it raises
  `MissingOrganizationFilterError`; defence-in-depth drops any cross-org
  hit; collections `knowledge_chunks` + `memories`, cosine, vector size
  configurable, default 768), `retrieval.py` (per-org filtered search +
  relevance threshold 0.05 + re-rank by cosine then keyword overlap),
  `citations.py` (a citation is valid only if the chunk exists in the
  same org AND the cited version is the current one; `valid_citations`
  drops invalid ones, never repairs), `grounding.py` (extractive
  grounded answers — verbatim sentences, max 6, with citations; honest
  "not in the documents" in the question's language when nothing is
  found), `ingestion.py` (validate → extract → detect language → scan
  for instructions → chunk → embed → upsert; Qdrant payload carries the
  full chunk `text` + `excerpt` + `document_name` so retrieval is
  self-contained — the AI service has no SQL access to chunk rows),
  `report.py` (structured Q&A report: question, answer, citations,
  sources used).
- **`app/memory/`** (new): `conversation.py` (bounded turns, max 20),
  `working.py` (per-execution scratchpad), `long_term.py` (org-filtered
  store/recall, scope + expiry rules), `retention.py` (conversation 90
  days after last access, episodic 1 year, long-term/semantic/
  org-knowledge while the org exists).
- **Wiring:** Research agent answers knowledge questions only from
  retrieved chunks (grounded answers are **extractive** in v1 — no LLM
  rephrase, so citation validity stays mechanical; see ADR-011 §2).
  Documentation builds the report; Analyst adds `knowledge_summary`.
  `app/graph/builder.py` + `runner.py` accept a `retriever` (passed to
  the Research node only). `app/api/routes/knowledge.py` (internal
  only): `POST /knowledge/ingest` (202, reads bytes from the shared
  volume, publishes `document.ingestion.completed/failed`),
  `GET /knowledge/documents/{id}/status`,
  `POST /knowledge/retrieve`,
  `DELETE /knowledge/documents/{id}/versions/{version}/points`,
  `GET /knowledge/collections` (schema + `vectorSizeVerified: false`).
  `app/messaging/consumer.py`: `IngestionCommandConsumer`
  (queue `nexus.ai.ingestion-commands`, `document.ingest`).
  `app/config.py`: `qdrant_vector_size` (768),
  `qdrant_knowledge_collection`, `qdrant_memories_collection`,
  `knowledge_storage_path` (`/app/data/knowledge`),
  `rag_chunk_tokens` (1000), `rag_overlap_tokens` (200), `rag_top_k` (5).
- **Injection hardening:** ingestion scans for instruction-like content
  and records `injection_flags`; flagged content is still indexed (the
  facts are real) but never obeyed — the grounded path only quotes
  sentences. Seeded malicious document in the evals proves it.
- **Eval harness:** `tests/evals/test_rag_eval_suites.py` + seeded
  fixtures `tests/fixtures/seeded/handbook_ar.txt`,
  `handbook_en.txt` (known facts: leave 21 days, hours 9–5 Sun–Thu,
  health insurance, salary last day of month) and `malicious_ar.txt`
  (facts + embedded instruction to exfiltrate data). New scorers in
  `app/evaluation/scorers.py` (`score_retrieval`,
  `score_citation_accuracy`, `score_unanswerable`).

### 1.2 .NET backend (`backend/`)

- **Domain:** `KnowledgeDocument` (Uploaded → Processing → Ready/Failed,
  Failed → Processing retry; `ErrorCode` is additive — entities §9.1 has
  only `error_message`, the code is needed for the contract error object),
  `KnowledgeChunk` (immutable once embedded), `Memory` (+
  `MemoryRetention`: conversation 90d after last access, episodic 365d),
  `Conversation` + `ConversationMessage`. File rules: PDF/DOCX/TXT/MD/
  CSV, 50 MB max (52,428,800 bytes). Migration
  `20261129_Phase5MemoryRag` (5 tables, CHECK constraints, indexes,
  hand-written) + snapshot updated consistently.
- **Application:** `Knowledge/` (DTOs + mapper; upload / delete /
  ask commands; list / get / versions / chunks queries),
  `Memory/` (conversation + memory-entry DTOs and queries).
  Upload: multipart, 202, `file_too_large` (413) / `unsupported_media_type`
  (415) returned from the **handler** (the validation behaviour maps
  every FluentValidation failure to 400, so the codes cannot live in the
  validator — see §6), idempotency `knowledge-upload:{key}`, same file
  name → new version (`LogicalDocumentKey` slug + `PreviousVersionId`).
  Ask: 202 with executionId + conversationId; 422 `unprocessable` when
  no indexed documents in scope, 404 for a foreign documentId,
  idempotency `knowledge-ask:{key}`; creates the execution with input
  `{knowledge_question: true, question, language, documentIds, topK,
  conversationId}` and publishes `execution.start` + `execution.started`
  + `knowledge.asked`. Delete: 409 when a running execution references
  the document; deletes Qdrant points per version + SQL rows + bytes
  (soft delete; hard delete after 30 days is a retention job, not this
  phase). Conversations: Member sees own only; Admin/Owner see all.
  `IAgentConfigSnapshotBuilder` extracted from the Phase 4 execution
  start (same snapshots, no behaviour change).
- **Infrastructure:** `LocalFileStorage` (bytes under
  `NEXUS_KNOWLEDGE_STORAGE_PATH`, default `data/knowledge` locally,
  `/app/data/knowledge` in Docker via the shared `knowledge-data`
  volume; layout `{orgId}/{documentId}/v{version}/{file}`; DB stores a
  relative path, never a URL), `DocumentEventConsumer` (queue
  `nexus.api.document-events`, bindings `document.*` + `knowledge.asked`,
  **Redis-backed event dedup** — the Phase 4 open issue, implemented for
  document events) + `DocumentEventApplier` (completed → Ready + chunk
  rows + superseded-version Qdrant points deleted; failed → Failed +
  error code; idempotent, org-scoped, stale-version events ignored),
  `RedisEventDedupStore` / `InMemoryEventDedupStore` (key
  `nexus:dedup:event:{eventId}`, TTL 24h),
  `AiServiceClient.DeleteVersionPointsAsync`,
  `MessagingEnvelope.BuildDocumentCommand` (no executionId).
  `ExecutionEventApplier` now appends a completed knowledge answer
  (with citations) to its conversation as the assistant message
  (idempotent by ExecutionId).
- **API:** `KnowledgeController` + `MemoryController` (routes per
  contracts §§10–11); `ApiControllerBase` maps `file_too_large` → 413,
  `unsupported_media_type` → 415, `service_unavailable` → 503.
  SignalR: `document.status_changed` on the NotificationHub
  (`org:{orgId}` group). `Program.cs` log line → Phase 5; the document
  consumer is registered as a hosted service.
- **Tests (28 new, every file starts with `using Xunit;`):**
  Domain 8 (file types, state machine, retention/scope),
  Application 11 (upload validation + versioning + idempotency, ask
  422/404/202, delete 409, conversation visibility),
  Infrastructure 5 (tenant isolation for documents/chunks/memories/
  conversations + applier completed/failed/supersede),
  Api 4 (error-code → HTTP-status mapping 422/413/415/404/409).

### 1.3 Docs / config

- **ADR-011** (new): Qdrant collections + cosine + configurable vector
  size; extractive grounded answers; versioning via point deletion;
  three-layer org isolation; ingested documents as untrusted data;
  Redis dedup for document events only.
- `backend/README.md` + `ai-service/README.md` (Phase 5 sections).
- `docker-compose.yml`: shared `knowledge-data` volume mounted at
  `/app/data/knowledge` in BOTH `api` and `ai-service`; new env vars
  `NEXUS_KNOWLEDGE_STORAGE_PATH`, `NEXUS_QDRANT_VECTOR_SIZE`,
  `NEXUS_RAG_CHUNK_TOKENS/OVERLAP/TOP_K`.
- `ai-service/.env.example` + `infrastructure/env/.env.example`:
  the same five vars. `backend/src/Nexus.Api/appsettings.json`:
  `Nexus:KnowledgeStoragePath` (`data/knowledge`).

## 2. Qdrant schema decision (see ADR-011)

| Collection | Points | Distance | Vector size |
|---|---|---|---|
| `knowledge_chunks` | one per chunk | cosine | `NEXUS_QDRANT_VECTOR_SIZE`, default **768 (EXPECTED, not verified)** |
| `memories` | one per memory entry | cosine | same |

Payload (knowledge): `organization_id` (mandatory), `document_id`,
`document_version`, `chunk_index`, `language`, `embedding_model`,
`document_name`, full chunk `text`, `excerpt`. **Every query MUST
filter `organization_id`** — the client rejects a query without it and
drops any cross-org hit the server returns. The vector size must be
verified against the running `nomic-embed-text:latest` before the first
real ingestion (§5.4); a mismatch raises `EmbeddingDimensionError` and
no points are written.

## 3. Internal .NET ↔ AI contract additions (extends Phase 4 §2)

- **Command** `document.ingest` → exchange `nexus.commands`, queue
  `nexus.ai.ingestion-commands`. Data: `documentId`, `fileName`,
  `contentType`, `sizeBytes`, `language`, `version`, `storagePath`
  (relative), `chunking {chunkTokens: 1000, overlapTokens: 200}`,
  `embeddingModel: "nomic-embed-text:latest"`. Envelope has no
  `executionId`.
- **Events** `document.ingestion.completed` / `.failed` → exchange
  `nexus.events`, queue `nexus.api.document-events`. Completed data:
  `documentId`, `version`, `status: "indexed"`, `chunkCount`,
  `embeddingModel`, `chunks[]` (`id` = Qdrant point id = SQL chunk row
  id, `chunkIndex`, `tokenCount`, `overlapTokens`, `text`). Failed data:
  `documentId`, `version`, `status: "failed"`, `error {code, message}`
  with codes `extraction_failed` / `chunking_failed` /
  `embedding_failed` / `indexing_failed` / `unsupported_content`.
  `knowledge.asked` (published by .NET on ask) is consumed by the same
  queue and is a no-op for SQL state (audit already written by the ask
  handler).
- **REST** `DELETE /knowledge/documents/{id}/versions/{version}/points?organizationId=...`
  (.NET → AI service, internal only) — superseded-version cleanup.
- **SignalR** `document.status_changed` → NotificationHub,
  group `org:{orgId}`, payload `{documentId, version, status, ...}`.
- **Status mapping:** SQL `Ready` = contract `"indexed"`.

## 4. What was verified here (2026-11-29, this VM)

Python (venv rebuilt from scratch in `/tmp/nexus-venv` — `/tmp` is
ephemeral here — with `pip install -e .[dev]`, which pulled
`qdrant-client==1.11.3`, `pypdf==5.1.0`, `python-docx==1.1.2` from PyPI):

```bash
cd ai-service
/tmp/nexus-venv/bin/python -m pytest -q
# 110 passed, 1 warning (starlette TestClient anyio DeprecationWarning only)
/tmp/nexus-venv/bin/python -m ruff check app tests
# All checks passed!
/tmp/nexus-venv/bin/python -m pytest -q -s tests/evals/test_rag_eval_suites.py
# RAG eval retrieval: precision=1.00 recall=1.00
# RAG eval unanswerable honesty rate: 1.00 (4 questions)
# 7 passed
```

.NET (no SDK, no Docker — static checks only, **not** a build):

```bash
python3 -c "import xml.etree.ElementTree as ET, glob; [ET.parse(f) for f in glob.glob('backend/src/*/*.csproj') + glob.glob('backend/tests/*/*.csproj')]"
# all 9 .csproj files XML well-formed
python3 -c "import yaml, json; yaml.safe_load(open('docker-compose.yml')); json.load(open('backend/src/Nexus.Api/appsettings.json'))"
# docker-compose.yml YAML OK; appsettings.json JSON OK
# .cs brace/paren/bracket balance: all new/edited files balanced
# (one false positive on Program.cs from the naive checker — net paren depth is 0)
# grep for hardcoded secrets in new code: none found
# env-var consistency: NEXUS_KNOWLEDGE_STORAGE_PATH / NEXUS_QDRANT_VECTOR_SIZE /
#   NEXUS_RAG_CHUNK_TOKENS / NEXUS_RAG_OVERLAP_TOKENS / NEXUS_RAG_TOP_K present in
#   docker-compose.yml + both .env.example files + the code that reads them (16 references)
# file tree vs folder-structure §5 Phase 5 rows: ai-service/app/rag/, app/memory/;
#   backend/.../Knowledge/ + Memory/; Qdrant collections — matches
```

**Cleaned up at the end:** `__pycache__` / `.pytest_cache` directories
and `ai-service/data/checkpoints.sqlite` (runtime artifacts left by
Phase 4 verification and by this phase's test runs) were removed from
the repo. No new runtime artifacts were left behind. (The verification
venv lived in `/tmp/nexus-venv`, outside the repo; `/tmp` is ephemeral.)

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

Expected: build succeeds; **all tests pass** (89 Phase 2–4 tests + the
28 new Phase 5 tests = 117). If a test fails, record the exact failure
here — do not "fix" it by weakening an assertion (especially the
tenant-isolation and applier tests).

### 5.2 Migration

```powershell
cd backend
dotnet ef database update --project src\Nexus.Api
dotnet ef migrations add VerifyPhase5NoChanges --project src\Nexus.Api
# Expected: the new migration is EMPTY (no model changes). If it is not
# empty, the hand-written snapshot drifted — fix the snapshot, do not
# hand-edit the model, and record what changed.
dotnet ef migrations remove --project src\Nexus.Api   # remove the empty verify migration
```

Expected: 5 new tables (`KnowledgeDocuments`, `KnowledgeChunks`,
`Memories`, `Conversations`, `ConversationMessages`) with the CHECK
constraints and indexes from the migration.

### 5.3 Docker stack + smoke

```powershell
cd <repo-root>
docker compose up -d --build
docker compose ps
curl.exe -i http://localhost:5000/health
curl.exe -i http://localhost:8000/health
curl.exe -i http://localhost:8000/ready
curl.exe -s http://localhost:8000/knowledge/collections
```

Expected: all containers healthy; `/ready` healthy only when Ollama +
Qdrant + .NET API are up; `/knowledge/collections` shows both
collections, `distance: Cosine`, `vectorSize: 768`,
`vectorSizeVerified: false` (until §5.4 is done).

### 5.4 Qdrant vector-size verification (DO THIS FIRST — before any real ingestion)

```powershell
# 1. Ask the running embedding model for one vector and count its dimensions:
curl.exe -s http://localhost:11434/api/embed -H "Content-Type: application/json" `
  -d '{"model":"nomic-embed-text:latest","input":"test"}' | `
  ForEach-Object { ($_ | ConvertFrom-Json).embeddings[0].Count }
# Expected: 768. If it is anything else, set NEXUS_QDRANT_VECTOR_SIZE to that
# number in .env, restart the stack (docker compose up -d --build), and record
# the real size here + in ADR-011. Do NOT edit the code default to hide it.
# 2. Confirm the collections were created with that size:
curl.exe -s http://localhost:6333/collections/knowledge_chunks
curl.exe -s http://localhost:6333/collections/memories
```

### 5.5 Python deps + tests on device

```powershell
cd ai-service
python -m venv .venv
.\.venv\Scripts\activate
pip install -e .[dev]
python -m pytest -q
python -m ruff check app tests
python -m pytest -q -s tests/evals/test_rag_eval_suites.py
```

Expected: 110 passed, ruff clean, same RAG eval numbers as §4
(precision 1.00 / recall 1.00, unanswerable honesty 1.00). If
`qdrant-client==1.11.3`, `pypdf==5.1.0` or `python-docx==1.1.2` fails to
install, record the version that does install and update `pyproject.toml`.

### 5.6 Seeded end-to-end first-use-case run (live Ollama + Qdrant)

Create an org and log in first (see `backend/README.md` — org creation
seeds the 9 agents). Save the token as `$token` and the org id as
`$orgId`. The seeded fixtures are
`ai-service/tests/fixtures/seeded/handbook_ar.txt` (Arabic) and
`handbook_en.txt` (English) — both state the same facts (leave 21 days,
hours 9–5 Sun–Thu, health insurance, salary last day of month).

```powershell
# 1. Upload the Arabic handbook (202 accepted):
curl.exe -s -X POST http://localhost:5000/api/v1/organizations/$orgId/knowledge/documents `
  -H "Authorization: Bearer $token" -H "Idempotency-Key: e2e-ar-1" `
  -F "file=@ai-service/tests/fixtures/seeded/handbook_ar.txt" -F "language=ar"
# 2. Poll the document until status is "indexed" (or check SignalR document.status_changed):
curl.exe -s "http://localhost:5000/api/v1/organizations/$orgId/knowledge/documents/<documentId>" `
  -H "Authorization: Bearer $token"
# 3. Ask in Arabic:
curl.exe -s -X POST http://localhost:5000/api/v1/organizations/$orgId/knowledge/ask `
  -H "Authorization: Bearer $token" -H "Content-Type: application/json" `
  -H "Idempotency-Key: e2e-ask-ar-1" `
  -d '{"question":"كم عدد أيام الإجازة السنوية؟","language":"ar"}'
# 4. Poll the execution until completed, then read its output:
curl.exe -s "http://localhost:5000/api/v1/organizations/$orgId/executions/<executionId>" `
  -H "Authorization: Bearer $token"
# 5. Upload the English handbook, wait for "indexed", then ask in English:
curl.exe -s -X POST http://localhost:5000/api/v1/organizations/$orgId/knowledge/ask `
  -H "Authorization: Bearer $token" -H "Content-Type: application/json" `
  -H "Idempotency-Key: e2e-ask-en-1" `
  -d '{"question":"How many days of annual leave do employees get?","language":"en"}'
# 6. Read the conversation (answer + citations must be there):
curl.exe -s "http://localhost:5000/api/v1/organizations/$orgId/conversations/<conversationId>" `
  -H "Authorization: Bearer $token"
```

Expected: both answers contain **"21"**, each with at least one
citation pointing at the right document and version, in the question's
language; the completed execution `output` is the report
(`question`, `answer`, `citations`, `sourcesUsed`, `found: true`);
the conversation shows the user question + the assistant answer with
citations. Record the wall-clock time per ask.

```powershell
# 7. Leakage check: create a SECOND org, upload a document there stating a
#    different fact (e.g. leave 99 days), ask the FIRST org the same question.
#    Expected: the first org's answer still says 21 — never 99 — and its
#    citations never reference the second org's document.
# 8. Unanswerable check: ask "What is the Wi-Fi password?" (not in any document).
#    Expected: completed execution, found: false, citations: [], answer says the
#    documents do not contain the answer (Arabic or English per the question) —
#    it must NOT invent a password.
# 9. Versioning check: re-upload handbook_ar.txt with the leave changed to 10 days.
#    Expected: new version (version 2), old version's chunks never surface —
#    ask again and the answer says 10, never 21; GET .../documents/<id>?version=1
#    still returns the v1 row for audit; GET .../chunks?version=1 lists v1 chunks.
# 10. Negative checks: ask with no indexed documents in a fresh org -> 422
#     unprocessable; ask with a documentId from another org -> 404 not_found;
#     upload a 51 MB file -> 413 file_too_large; upload a .exe -> 415
#     unsupported_media_type.
```

## 6. Deviations from Phase 1 (with reasons)

1. **`KnowledgeDocument.ErrorCode` is additive.** Entities §9.1 has
   only `error_message`; the contract §10.1 error object is
   `{code, message}`, so the code column was added. No Phase 1 field
   was changed.
2. **Upload 202 `id` is the new version row's id.** Contract §10.3 says
   re-uploading creates "a new version of the same document (same id,
   version incremented)"; the entities doc §9.1 says a re-upload creates
   a NEW row via `PreviousVersionId`. The row model was kept (it is the
   entities doc's explicit design); the logical document is identified
   by `LogicalDocumentKey`, and `GET ?version=` / `/versions` resolve
   within it. Recorded in ADR-011 §3.
3. **`ApiControllerBase` maps three new error codes** (`file_too_large`
   → 413, `unsupported_media_type` → 415, `service_unavailable` → 503).
   The contract requires 413/415 for upload; the base previously had no
   mapping for them.
4. **Size/type checks live in the upload handler, not the validator.**
   The MediatR validation behaviour maps every FluentValidation failure
   to 400 `validation_failed`, which would have hidden the contract's
   413/415. The validator still checks shape (non-empty bytes/name,
   title length, language).
5. **`IAgentConfigSnapshotBuilder` extracted from Phase 4 code.**
   The Phase 4 `StartAdhocExecutionCommandHandler` built agent-config
   snapshots inline; the ask handler needs the same snapshots, so the
   logic was extracted to a shared service and the Phase 4 handler now
   calls it. No behaviour change (same fields, same defaults).
6. **`IRealtimeNotifier` gained `DocumentStatusChangedAsync`.**
   Additive method (SignalR `document.status_changed`); no existing
   method changed.
7. **Execution-event dedup stays in-memory (partial Redis dedup).**
   See ADR-011 §6: Redis dedup was implemented for the document-event
   stream only; the Phase 4 execution-event consumer was left untouched
   to avoid a behaviour change to Phase 4 code. Carried forward in §7.
8. **`Program.cs` log line** changed Phase 4 → Phase 5 (cosmetic).
9. **`LocalFileStorage` reads `NEXUS_KNOWLEDGE_STORAGE_PATH` first.**
   The codebase convention is flat `NEXUS_*` env vars read directly
   (e.g. `NEXUS_AI_SERVICE_URL` in HealthEndpoints); the appsettings key
   `Nexus:KnowledgeStoragePath` is the fallback. Noted because the same
   flat-vs-section inconsistency exists for `Nexus:AiServiceUrl` in
   `DependencyInjection.cs` (pre-existing, Phase 4) — see §7 item 8.

## 7. Open issues (carried forward + new)

**Carried forward from Phase 4 (unchanged):**

1. Duplicate LLM call on resume (the interrupted agent's call runs twice).
2. Checkpoint serde warnings (unregistered `StepRecord`/`TokenUsage` types) — non-fatal.
3. Pause/resume/retry are between-steps only; they do not stop a running graph invocation.
4. AI internal API has no auth in v1 (localhost only).
5. General-model recommendation still open (decide BY EVALUATION, never by hardcoding).
6. Live DuckDuckGo search unverified (TLS interception in the build VM).
7. `RabbitMQ.Client 7.1.2` + `pyodbc 5.2.0` unverified on device.
8. `/ready` wording differs slightly between the .NET API and the AI service.
9. SignalR groups are notification-only.
10. **Execution-event Redis dedup still in-memory** (Phase 4 open issue,
    partially addressed: only document events moved to Redis in this phase).

**New / Phase 5:**

11. **Qdrant vector size 768 is EXPECTED, not verified** — must be
    verified against the running `nomic-embed-text:latest` before the
    first real ingestion (§5.4). If the model reports a different
    dimension, set `NEXUS_QDRANT_VECTOR_SIZE` and record the real size.
12. **.NET build/test/migration never ran here** (no SDK/Docker in this
    VM). §5.1–§5.2 must pass on Mohamed's device before Phase 5 is
    considered done; the hand-written migration + snapshot are the
    highest-risk items (a drifted snapshot shows up as a non-empty
    `VerifyPhase5NoChanges` migration).
13. **Grounded answers are extractive** (verbatim sentences) in v1 —
    an LLM rephrase is a later-phase option behind the same citation
    validator.
14. **No OCR** for scanned documents (a scanned PDF fails honestly with
    `extraction_failed`).
15. **Hard delete 30 days after soft delete** (retention, entities §4)
    has no background job yet — soft-deleted documents, chunks and
    Qdrant points are retained until one is built (Phase 6+ or a
    maintenance task).
16. **In-memory dedup/idempotency fallbacks** are single-instance only —
    the startup log says so loudly when Redis is unavailable; the
    deployment is single-instance local, so this matches the current
    topology.
17. **`.NET` `Nexus:AiServiceUrl` vs `NEXUS_AI_SERVICE_URL`**: the DI
    registration reads the appsettings key while compose sets the flat
    env var (and `HealthEndpoints` reads the flat var). In Docker the
    HttpClient base address may fall back to `http://localhost:8000`
    from appsettings — verify the AI-service calls actually reach the
    ai-service container (§5.6 step 3–4 will prove it) and, if wrong,
    align the DI read with the flat var.
18. **Delete with an unreachable AI service** returns
    `indexing_failed` after the SQL delete (Qdrant points may linger).
    The failure is audit-logged with the versions affected; a retry of
    the point deletion is manual for now.
