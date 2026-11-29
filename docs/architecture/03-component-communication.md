# NEXUS AI — Component Communication (Phase 1)

> **Status:** Proposal for approval. Docs only — no services are running, no flow has been executed or tested.
>
> **Parent document:** [`../README.md`](../README.md) (locked decisions) · [`01-architecture-proposal.md`](01-architecture-proposal.md) (architecture) · [`02-folder-structure.md`](02-folder-structure.md) (where the code will live)

## ملخص عربي

هذا المستند يشرح بالتفصيل كيف تتواصل مكونات NEXUS AI في أول حالة استخدام حقيقية — مساعد المعرفة للشركة: المستخدم يرفع مستندات ويسأل سؤالًا، فيعمل الوكلاء (المشرف ← التخطيط ← البحث/RAG ← المراجعة ← التوثيق)، ثم تأتي الموافقة البشرية، ثم يصل التقرير للمستخدم مع الاستشهادات، مع تحديثات لحظية عبر SignalR. كما يحدد حدود التزامن/عدم التزامن، ومسارات الفشل (ماذا يحدث عند تعطل كل مكوّن).

---

## 1. Scope: The First Use Case Only

**Use case: Company Knowledge Assistant.**

1. A user (employee of an Organization) uploads company documents (PDF / DOCX / TXT / Markdown / CSV, ≤ 50 MB per file, Arabic and/or English).
2. The documents are chunked (~1,000 tokens, ~200 overlap), embedded with `nomic-embed-text:latest`, and stored in Qdrant with strict `organization_id` filtering.
3. The user asks a question in Arabic or English.
4. Agents answer with citations and produce a report.
5. A human approver (Organization Admin/Owner by default) approves the report before it is delivered as final.
6. The user sees live progress throughout, via SignalR.

This flow deliberately exercises **Supervisor → Planning → Research (RAG) → Reviewer → Documentation** — and **no risky tool**. Web Search is available to Research in principle, but the first-use-case flow below uses RAG over the organization's own documents as the primary source; Web Search is used only if Planning explicitly includes it and the question needs external facts. The Email tool and the Database (read-only) tool are **not** used in this flow. The Developer, Database, Testing, and Analyst agents are **not** on the path for this use case — they exist in the graph for later use cases and are not invoked here.

**Language:** the user's effective language (per-Organization setting, per-user override, default Arabic) governs the UI, the question, the agents' working language, and the report. Citations keep the source document's original language; the report text follows the user's language.

---

## 2. Components in This Flow

| Short name | Full component | Port (local) | Role in this flow |
|---|---|---|---|
| Browser | Angular SPA | 4200 | Upload, ask, watch progress, review/approve (admin), read report |
| API | .NET API (ASP.NET Core .NET 10) | 5000 | Auth, tenancy, validation, system of record, job publishing, SignalR push, approval enforcement |
| AI | AI service (Python, FastAPI, LangGraph) | 8000 | Graph execution: the 5 agents on this path, RAG, report drafting |
| SQL | SQL Server | 1433 | `KnowledgeDocuments`, `Executions`, `ApprovalRequests`, `AuditLogs`, etc. |
| Redis | Redis | 6379 | SignalR backplane, rate-limit counters, idempotency keys |
| MQ | RabbitMQ | 5672 / 15672 | `nexus.knowledge.ingest`, `nexus.executions.start`, `nexus.executions.events` |
| Qdrant | Qdrant | 6333 / 6334 | Vector storage + org-filtered retrieval |
| Ollama | Ollama | 11434 | `nomic-embed-text:latest` (embeddings), `qwen2.5-coder:7b` (generation for code agents — **not** the default for this flow's planning agents; see §3.3) |

---

## 3. End-to-End Flow

### 3.1 Stage A — Upload & Ingest (asynchronous)

The user uploads documents **before** asking. Ingestion is asynchronous because embedding a 50 MB document takes longer than a request should live.

| Step | Actor → Actor | What happens | Durable effect |
|---|---|---|---|
| A1 | Browser → API | `POST /api/v1/knowledge-documents` (multipart: file + metadata). API validates: auth, permission (`knowledge.upload`), org, file type allow-list (PDF/DOCX/TXT/Markdown/CSV), size ≤ 50 MB, content-type by inspection. | — |
| A2 | API → SQL | Insert `KnowledgeDocument` (status `Uploading` → `Uploaded`) + `KnowledgeDocumentVersion` (version 1). Store the file on the local volume (`backend/.../Infrastructure/Storage`). | `KnowledgeDocuments`, `KnowledgeDocumentVersions` rows |
| A3 | API → MQ | Publish `nexus.knowledge.ingest` with `{ documentId, version, organizationId, userId, idempotencyKey }`. | Message on the queue |
| A4 | API → Browser | `202 Accepted { documentId, version, status: "Queued" }`. The browser shows "processing" — it does **not** wait. | — |
| A5 | MQ → AI | AI consumer picks up the message. Marks progress via events (see Stage A, events). | — |
| A6 | AI (RAG) | Extract text → chunk (~1,000 tokens, ~200 overlap) → embed each chunk with `nomic-embed-text:latest` (Ollama :11434) → upsert to Qdrant with payload `{ organization_id, document_id, chunk_id, version, language }`. Chunk metadata is recorded for SQL Server via an event (A7). | Vectors in Qdrant |
| A7 | AI → MQ → API | Publish `nexus.executions.events`-family ingestion event (or a dedicated ingestion event — final name in Phase 2/5): `{ documentId, status: "Ready" | "Failed", chunkCount, error? }`. API persists `KnowledgeChunk` metadata rows and sets the document status to `Ready` (or `Failed` with error details). | `KnowledgeChunks` rows; document status |
| A8 | API → Browser | SignalR push: document is `Ready` (or `Failed` with a readable reason). | — |

**Failure in Stage A:** see §5, rows F1–F3. The key rule: a failed ingestion never leaves a document marked `Ready`, and a retry reuses the same idempotency key so chunks are not duplicated in Qdrant.

### 3.2 Stage B — Ask a Question (asynchronous execution)

| Step | Actor → Actor | What happens | Durable effect |
|---|---|---|---|
| B1 | Browser → API | `POST /api/v1/executions` with `{ workflowId: "company-knowledge-assistant", input: { question, language? }, idempotencyKey }`. API validates: auth, permission (`executions.start`), org, question non-empty, language resolved (per-user override → per-org setting → default Arabic). | — |
| B2 | API → SQL | Insert `Execution` (status `Queued`), `ExecutionStep` rows (planned, from the pinned workflow version), `TokenUsage` (zeroed). Generate the Execution ID here — the AI service never invents it. | `Executions` row (the system-of-record execution) |
| B3 | API → MQ | Publish `nexus.executions.start` with `{ executionId, organizationId, userId, workflowId, workflowVersion, input, language, agentConfigurationSnapshot, idempotencyKey }`. The agent configuration snapshot is included so a config change mid-run cannot change a running execution. | Message on the queue |
| B4 | API → Browser | `202 Accepted { executionId, status: "Queued" }`. The browser joins the SignalR group for this execution and shows live progress. | — |
| B5 | MQ → AI | AI consumer starts the LangGraph run for this Execution ID (checkpointed, so it can pause/resume). | LangGraph checkpoint |
| B6 | AI → MQ → API → Browser | After **every** agent step, the AI service publishes an event on `nexus.executions.events`: `{ executionId, step, agent, status, tokensUsed, timestamp }`. The API persists it as `ExecutionStep`/`ExecutionEvent` and pushes it over SignalR. The browser shows: current agent, step, elapsed time. | `ExecutionSteps`, `ExecutionEvents` rows |
| B7 | AI (graph) | The graph runs (detail in §3.3). On completion it publishes `execution finished` with the draft report + citations, **or** `approval needed` — see Stage C. | — |

### 3.3 Stage B (detail) — Inside the Graph

The graph for this use case is a fixed path with conditional branches. Agent names are exact; the order is the designed order, not an accident of implementation.

```
Supervisor → Planning → Research (RAG) → Reviewer → Documentation → [approval interrupt] → Done
                ↑              |               |              |
                └──── (re-plan / re-retrieve on Reviewer rejection, bounded retries)
```

| Node | Agent | Input | Output (structured, Pydantic-validated) | Tools allowed |
|---|---|---|---|---|
| 1 | **Supervisor** | User question, language, org context, workflow version | Execution plan handle: goal restated, success criteria, routing decision (start Planning). Owns cancellation/timeout checks at every node boundary. | None (orchestration only — the Supervisor does not call tools directly in this use case) |
| 2 | **Planning** | Goal + success criteria | Ordered plan: sub-questions for Research (e.g. "what does the policy say about X?", "which documents cover Y?"), dependencies, what counts as sufficient evidence. | None (planning only) |
| 3 | **Research** | Plan sub-questions | Cited evidence: list of `{ chunkId, documentId, documentVersion, excerpt, relevanceScore }` retrieved from Qdrant, **always** with `organization_id` filter. If Planning included an external-fact sub-question, Web Search may be called for that sub-question only. | RAG retrieval (mandatory), Web Search (only if planned) |
| 4 | **Reviewer** | Research evidence + plan | Verdict: `accept` (evidence sufficient, citations resolve to real in-org chunks) or `reject` (with a specific gap: which sub-question is unanswered, what to re-retrieve). On `reject`, the graph routes back to Planning (re-plan) or Research (re-retrieve), **bounded** by max iterations (see §4). On `accept`, routes to Documentation. | None (validation only — the Reviewer never invents evidence) |
| 5 | **Documentation** | Accepted evidence + plan + language | Draft report in the user's language: answer, reasoning summary, citation list (each citation must resolve to a chunk the Reviewer accepted). | None |
| 6 | **Approval interrupt** | Draft report | Graph **pauses** (checkpoint saved). Nothing is delivered as final until a human approves. | — (human gate, not a tool) |

**Model note for this flow (§3.3, read with the README):** the generation model for the planning/reasoning agents on this path (Supervisor, Planning, Research, Reviewer, Documentation) is a **general model chosen by evaluation in Phase 4** (candidates `qwen2.5:14b-instruct` or `qwen3:8b`). `qwen2.5-coder:7b` is the locked generation model for the Developer / Database / Testing agents — it is **not** the default for this flow, because it is code-specialised and weaker at general reasoning and Arabic planning. Until Phase 4 selects the general model, no agent on this path is assigned `qwen2.5-coder:7b` as its default. The per-agent model is configuration (`AgentConfiguration`), so the selection is a config change, not a code change.

**Structured I/O:** every node returns a Pydantic-validated object. If validation fails, the node retries with the validation error fed back (bounded retries — see §4). After the bound is hit, the execution fails gracefully with error details recorded (see §5, F6).

### 3.4 Stage C — Human Approval (the gate)

| Step | Actor → Actor | What happens | Durable effect |
|---|---|---|---|
| C1 | AI → MQ → API | Graph reaches the approval interrupt: publishes `approval needed` with `{ executionId, draftReportId, summary }`. API creates an `ApprovalRequest` (status `Pending`, `expiresAt = now + 24h`, `approverRole = Organization Admin/Owner`). | `ApprovalRequests` row |
| C2 | API → Browser | SignalR push to the approver(s): "Approval needed — Execution <id>". The approval inbox (`frontend/features/approvals/`) shows the draft report + citations. | — |
| C3 | Admin → API | `POST /api/v1/approvals/{id}/decide` with `{ decision: "Approve" | "Reject" | "RequestModification", comment? }`. API validates: caller is Org Admin/Owner, request is still `Pending` and not expired, caller is in the same organization. | — |
| C4a | **Approve** | API inserts `ApprovalDecision` (audit), sets `ApprovalRequest` → `Approved`, publishes a resume message to the AI service. The graph resumes from its checkpoint, marks the execution `Completed`, and the final report is stored. | `ApprovalDecisions` row; execution `Completed` |
| C4b | **Reject** | API inserts `ApprovalDecision`, sets request → `Rejected`, execution → `Rejected` (terminal). The draft is kept for audit but is **not** delivered as final. The user is notified via SignalR. | `ApprovalDecisions` row; execution `Rejected` |
| C4c | **Request modification** | API inserts `ApprovalDecision` (with the requested changes), sets request → `ModificationRequested`, and the graph resumes at **Reviewer** (or Planning, per the modification note) with the approver's comment as input. The graph then re-runs Reviewer → Documentation and returns to a **new** `ApprovalRequest` (the old one stays in the audit trail; a modification never reuses an expired or decided request). | New `ApprovalRequest` on the second pass |
| C5 | API → Browser | SignalR: final report available (approved), or rejection/modification notice. The browser shows the report with its citation list. | — |

**Rules that have no exception:** the approval is enforced in the .NET API **and** in the graph interrupt — there is no code path (API endpoint, queue message, or admin shortcut) that marks a gated execution `Completed` without an `ApprovalDecision` row. Approval expires after 24 hours (`ApprovalRequest` → `Expired`, execution → `Expired`/`Failed` with error details; the user may start a new execution). A second approver for financial/delete actions is **not** part of this flow — it is a Phase 6 extension.

### 3.5 Stage D — Delivery

| Step | Actor → Actor | What happens |
|---|---|---|
| D1 | API → SQL | Final report stored (linked to the `Execution`, with its citation list). `Execution` → `Completed`, with final token usage + cost estimate (compute time, not a token bill). |
| D2 | API → Browser | SignalR: `execution completed`. The browser loads the report via `GET /api/v1/executions/{id}` (or the report endpoint defined in Phase 6) and renders it with clickable citations (each citation opens the source chunk/document). |
| D3 | (Audit) | `AuditLogs` records: execution started/completed, approval requested/decided, report delivered. The full step history remains queryable by Execution ID. |

---

## 4. Mermaid Sequence Diagram (Full Flow)

```mermaid
sequenceDiagram
    autonumber
    actor User as User (browser)
    actor Admin as Org Admin / Owner
    participant FE as Angular SPA :4200
    participant API as .NET API :5000
    participant SQL as SQL Server :1433
    participant MQ as RabbitMQ :5672
    participant AI as AI Service :8000
    participant Qdrant as Qdrant :6333
    participant Ollama as Ollama :11434

    Note over User,Ollama: Stage A — Upload & ingest (async)
    User->>FE: Upload document (PDF/DOCX/TXT/MD/CSV, ≤50 MB)
    FE->>API: POST /api/v1/knowledge-documents
    API->>SQL: Insert KnowledgeDocument + Version (Uploaded)
    API->>MQ: nexus.knowledge.ingest {documentId, orgId}
    API-->>FE: 202 Accepted {documentId, Queued}
    MQ->>AI: Consume ingest job
    AI->>Ollama: Embed chunks (nomic-embed-text:latest)
    AI->>Qdrant: Upsert vectors + payload {organization_id, ...}
    AI->>MQ: Ingestion event {documentId, Ready, chunkCount}
    MQ->>API: Persist KnowledgeChunks, document → Ready
    API->>FE: SignalR: document Ready

    Note over User,Ollama: Stage B — Ask (async execution)
    User->>FE: Ask question (Arabic/English)
    FE->>API: POST /api/v1/executions {workflow, question, idempotencyKey}
    API->>SQL: Insert Execution (Queued) + Steps
    API->>MQ: nexus.executions.start {executionId, orgId, configSnapshot}
    API-->>FE: 202 Accepted {executionId, Queued}
    MQ->>AI: Consume start — LangGraph run begins
    AI->>AI: Supervisor → Planning → Research
    AI->>Qdrant: Retrieve (filter: organization_id == orgId)
    AI->>Ollama: Generate (general model — Phase 4 selection)
    AI->>AI: Reviewer (accept? else bounded re-plan/re-retrieve)
    AI->>AI: Documentation → draft report + citations
    loop Per step
        AI->>MQ: nexus.executions.events {executionId, agent, step, tokens}
        MQ->>API: Persist ExecutionStep/Event
        API->>FE: SignalR: live progress
    end

    Note over User,Ollama: Stage C — Human approval (gate, 24 h expiry)
    AI->>MQ: Approval needed {executionId, draftReportId}
    MQ->>API: Create ApprovalRequest (Pending, expires +24h)
    API->>FE: SignalR to Admin: approval needed
    Admin->>FE: Review draft + citations
    FE->>API: POST /api/v1/approvals/{id}/decide {Approve/Reject/RequestModification}
    API->>SQL: Insert ApprovalDecision (audit)
    alt Approve
        API->>MQ: Resume execution
        MQ->>AI: Resume from checkpoint
        AI->>MQ: Execution finished
    else Reject
        API->>SQL: Execution → Rejected
    else Request modification
        API->>MQ: Resume at Reviewer with comment
        MQ->>AI: Re-run Reviewer → Documentation → new ApprovalRequest
    end

    Note over User,Ollama: Stage D — Delivery
    MQ->>API: Persist final report, Execution → Completed
    API->>FE: SignalR: execution completed
    FE->>API: GET /api/v1/executions/{id}
    API->>SQL: Load report + citations
    API-->>FE: Report + citations
    FE->>User: Report with clickable citations
```

---

## 5. Sync vs Async Boundaries

| Interaction | Sync or async | Why |
|---|---|---|
| Browser → API: login, reads (`GET` single resources, lists), approval decision `POST` | **Sync** (HTTP request/response) | Fast, transactional, user is waiting for a direct answer. Approval decision is sync at the API (the decision is recorded immediately); resuming the graph is async after it. |
| Browser → API: upload document, ask a question | **Async** (accept + queue) | Work takes minutes (embedding, multi-agent execution). `202 Accepted` + SignalR progress; the browser never holds a request open. |
| API → AI: start execution, start ingestion | **Async** (RabbitMQ) | Decouples API availability from AI-service speed; survives AI-service restarts; retries with backoff. |
| API → AI: status check, cancel, health | **Sync** (REST) | Control-plane calls: immediate, small, need a direct answer (is it running? did the cancel land?). |
| AI → API: step events, completion, approval-needed | **Async** (RabbitMQ) | Events must not be lost if the API is briefly down; the API persists them and pushes to SignalR when it can. |
| API → Browser: progress, approval prompts, completion | **Push** (SignalR) | Live updates without polling. Polling (`GET /executions/{id}`) is the fallback if SignalR drops. |
| AI → Ollama / Qdrant | **Sync** (HTTP/gRPC, with timeouts) | Local, fast, request-scoped calls inside a graph node. Each has a timeout; a timeout is a node failure, handled by §5. |
| AI internal: agent → agent | **In-graph** (LangGraph state) | No network hop; agents share typed state, not messages over a queue. |

**Rule of thumb:** if the user is waiting for a *result* that takes > a few seconds, it is async. If the user is waiting for a *confirmation* that a record changed, it is sync.

---

## 6. Failure Paths

Every failure records error details on the `Execution` (or document / approval) and notifies the user — a failure is never silent, and a partial result is never presented as complete.

| # | Failure | Detection | Behaviour | User sees |
|---|---|---|---|---|
| F1 | Upload invalid (wrong type, > 50 MB, unreadable content-type) | API validation (A1) | Rejected immediately, `400` with a specific reason; nothing is stored, nothing queued. | "File rejected: <reason>" — immediately, no phantom "processing" state. |
| F2 | Ingestion fails (extraction error, Ollama down, Qdrant down) | AI consumer error / timeout (A5–A6) | Retry with backoff (bounded, idempotent — same idempotency key, no duplicate chunks). After the bound: ingestion event `Failed` with error details; document → `Failed`. | SignalR: "Document failed to process: <reason>. Try again." The document stays listed as `Failed`, not `Ready`. |
| F3 | Qdrant returns another org's chunks (filter bug — must never happen) | Retrieval layer asserts `organization_id` filter present; isolation tests (§7 of doc 01) | Retrieval is rejected before results are used; execution fails with an internal error; incident is logged as a security event. | Generic "Something went wrong" (no data leaked, no detail about the filter). |
| F4 | AI service down when the API publishes `nexus.executions.start` | RabbitMQ holds the message (durable queue) | Message waits; execution stays `Queued`. When the AI service returns, it consumes normally. If the queue ages past a limit (Phase 6 value), the execution is marked `Failed` with "AI service unavailable". | Progress shows "Queued — waiting for the AI service" (not a hang with no message). |
| F5 | Ollama slow / down mid-execution | Per-call timeout in the LLM provider (AI) | The node fails; graph retries the node (bounded). After the bound: execution → `Failed` with error details (which agent, which call, timeout value). Checkpoint is kept, so an operator can inspect — the execution is **not** silently resumed later without a new user action. | "The answer could not be completed: the language model timed out. Try again." |
| F6 | LLM returns invalid structured output | Pydantic validation in the node | Bounded retry with the validation error fed back to the model. After the bound: execution → `Failed` with error details. No invalid output is shown to the user or passed to the next agent. | "The answer could not be completed. Try again." |
| F7 | Reviewer rejects repeatedly (evidence gap) | Max-iterations guard in the graph | After the max (value set in Phase 4; proposed starting point: 3 re-plan/re-retrieve cycles), the graph stops and the execution → `Failed` with "insufficient evidence" + which sub-questions were unanswered. | "No sufficient answer was found in your documents for: <sub-questions>. Try uploading more documents or rephrasing." — an honest gap, not a hallucinated answer. |
| F8 | Approval expires (24 h, no decision) | API background check / expiry on read | `ApprovalRequest` → `Expired`; execution → `Expired`; the draft is kept for audit. | Approver and user are notified: "Approval expired — start a new request if still needed." |
| F9 | User cancels mid-execution | `POST /executions/{id}/cancel` (API → AI, sync) | AI checks the cancellation flag at the next node boundary and stops; execution → `Cancelled`; partial steps remain in history. No further tool calls are made after cancellation is observed. | "Execution cancelled." Partial progress stays visible as history, not as a result. |
| F10 | SignalR drops (browser loses live updates) | Browser reconnects; fallback polling | Browser falls back to polling `GET /api/v1/executions/{id}` until SignalR reconnects. No progress is lost — the API is the source of truth, SignalR is only the push channel. | Brief "reconnecting…" indicator; progress resumes. |
| F11 | API down while AI publishes events | RabbitMQ holds events; API consumes on return | Events are durable; on recovery the API persists them in order and pushes the latest state over SignalR. The execution is not marked failed just because the API was briefly down. | Progress may pause, then catch up. |
| F12 | RabbitMQ down | Publisher confirms / health checks | API cannot publish: upload/ask returns `503` with "service temporarily unavailable" (not a fake `202`). Messages are not accepted into a void. | "Service temporarily unavailable — try again shortly." |
| F13 | Duplicate request (double-click / retry) | Idempotency key on `POST /executions` and on ingestion | Second request with the same key returns the original Execution ID / document ID instead of creating a second execution or duplicating chunks. | User sees one execution, not two. |

**Timeouts and retry bounds** (exact numbers are Phase 4/6 configuration, not Phase 1 guesses — the values below are proposed starting points for those phases to confirm):

| Bound | Proposed starting point | Set in |
|---|---|---|
| Per LLM call timeout | 120 s | Phase 4 |
| Per node retry (validation / transient) | 2 retries | Phase 4 |
| Reviewer re-plan / re-retrieve cycles | 3 cycles | Phase 4 |
| Max execution wall-clock time | 15 min (first use case) | Phase 6 |
| Max iterations (graph) | 25 node executions | Phase 6 |
| RabbitMQ job retry (ingestion / start) | 3 attempts, exponential backoff | Phase 2 |
| Approval expiry | **24 h (locked)** | — |

---

## 7. Data Passed at Each Boundary (Contracts — Summary)

Exact schemas are defined by the phase that implements them (Pydantic in the AI service, DTOs + FluentValidation in .NET). The invariants below are fixed now so the schemas cannot drift from them later.

| Boundary | Invariant |
|---|---|
| Browser → API | Every request carries the user JWT. The client never sends `organizationId` — the API derives it from the JWT claims. A client-supplied org ID is ignored. |
| API → MQ (`nexus.executions.start`) | Must include: `executionId`, `organizationId`, `userId`, `workflowId`, `workflowVersion`, `input`, `language`, `agentConfigurationSnapshot`, `idempotencyKey`, `correlationId`. Missing `organizationId` → message rejected by the consumer. |
| API → MQ (`nexus.knowledge.ingest`) | Must include: `documentId`, `documentVersion`, `organizationId`, `userId`, `idempotencyKey`, `correlationId`. |
| AI → MQ (`nexus.executions.events`) | Must include: `executionId`, `organizationId`, `step`, `agent`, `status`, `tokensUsed`, `timestamp`, `correlationId`. The API validates `organizationId` matches the execution's org before persisting. |
| AI → Qdrant | Every point payload includes `organization_id`; every query includes `organization_id == <org>` as a mandatory filter. |
| AI → Ollama | Embedding calls use `nomic-embed-text:latest`; generation calls use the per-agent configured model (see §3.3). No secrets are sent in prompts. |
| API → Browser (SignalR) | Groups are per `(organizationId, userId)` for personal events and per `(organizationId, approverRole)` for approval events. A connection only joins groups for its own org. |
| API → AI (REST control) | Internal service credential + `X-Correlation-Id` on every call; timeout enforced; never forwards the user's JWT as the service credential. |

---

## 8. What This Document Does Not Decide

| Item | Decided in |
|---|---|
| Exact Pydantic schemas / C# DTO field lists | Phase 4 (AI) / Phase 3 & 6 (.NET) |
| Exact RabbitMQ exchange/queue names (proposed names are in §2 of doc 01) | Phase 2 |
| Exact timeout / retry numbers (proposed starting points in §6) | Phase 4 (LLM/node) / Phase 6 (execution) / Phase 2 (queue) |
| General generation model for Supervisor/Planning/Research/Reviewer/Documentation | Phase 4, by evaluation |
| Qdrant collection names and schema | Phase 5 |
| Report rendering format (HTML view vs downloadable file, PDF export) | Phase 6/7 — the report is stored and shown in the browser in this flow; export formats are a later decision |
| Email / Web Search providers | Phase 4 |

---

## 9. Approval Checklist for This Document

Mohamed — approving this document means agreeing to:

- [ ] The Stage A–D flow for the Company Knowledge Assistant, including that it uses Supervisor → Planning → Research (RAG) → Reviewer → Documentation, and no risky tool.
- [ ] That uploads and questions are asynchronous (`202 Accepted` + SignalR), and that sync REST is only for control (status / cancel / health).
- [ ] That the approval gate works as in Stage C: single approver (Org Admin/Owner), 24 h expiry, approve / reject / request-modification, never bypassable, modification re-runs Reviewer → Documentation under a new approval request.
- [ ] That the generation model for the planning agents on this path is chosen by evaluation in Phase 4 (not `qwen2.5-coder:7b` by default).
- [ ] The failure paths in §6 — in particular that a failure is never silent and a partial result is never presented as complete.
- [ ] The sync/async boundaries in §5 and the contract invariants in §7.
