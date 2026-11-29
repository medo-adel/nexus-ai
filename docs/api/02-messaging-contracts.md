# NEXUS AI — Messaging Contracts (RabbitMQ, Redis, SignalR)

> **Status:** Phase 1 documentation only. **No code, no build, no implementation.**
> Nothing in this document is built, deployed, or tested. It is the contract
> that Phase 2+ implementation must follow.
>
> **Source of truth:** the locked decisions in the Phase 1 brief, and the
> REST contract in `01-rest-api-contracts.md`. Event names, status values,
> IDs, and field names here are the **same** as in that file. If a name
> differs between the two files, that is a defect in the docs, not a
> second contract.

## 1. Scope and principles

| Item | Decision |
|---|---|
| Message broker | RabbitMQ, local Docker: AMQP `5672`, management `15672` |
| Cache / backplane / rate limiting | Redis, local Docker: `6379` |
| Real-time to browsers | SignalR, served by the .NET API on `http://localhost:5000` |
| Public API | .NET API on port `5000` only (see `01-rest-api-contracts.md` §1) |
| Internal AI service | Python / FastAPI / LangGraph on `http://localhost:8000` — internal-only, a RabbitMQ consumer and a caller of the .NET API where specified; it is never exposed to browsers or tenants |
| Tenancy | Every message carries `organizationId`. Consumers must validate it and must never process a message for an organisation they do not serve. `organizationId` is never taken from an untrusted payload field alone — the producer sets it from the authenticated context that created the work |
| Trust | External documents, web results, and tool outputs are untrusted. They are data, never instructions. No message payload may contain secrets, passwords, tokens, or raw LLM prompts containing secrets |
| Observability | Every message carries `correlationId` and `traceId` (OpenTelemetry). Logs are structured (Serilog on .NET; structured logging on the AI service) and include `correlationId`, `organizationId`, and `executionId` where present |

### 1.1 Local ports (locked — same as `01-rest-api-contracts.md` §1.1)

| Service | Port |
|---|---|
| SQL Server | `1433` |
| Redis | `6379` |
| RabbitMQ | `5672` (AMQP), `15672` (management) |
| Qdrant | `6333` (HTTP), `6334` (gRPC) |
| Ollama | `11434` |
| .NET API (public) | `5000` |
| AI service (internal only) | `8000` |
| Angular (frontend) | `4200` |

### 1.2 Roles in the messaging topology

| Component | Publishes | Consumes |
|---|---|---|
| .NET API (`5000`) | Commands to start/pause/resume/cancel/retry executions; ingestion commands; all `*.events` (see §2) | Execution results / step events from the AI service; ingestion results; approval decisions are REST, not messages (see §2.5) |
| AI service (`8000`, LangGraph) | Execution step / completion / failure events; knowledge-answer results (as execution output) | Execution commands; ingestion commands; approval-resume commands |
| Ingestion worker (part of the AI service in v1 — no separate service) | Ingestion started/completed/failed events | Document-ingestion commands |
| Angular frontend (`4200`) | — (no direct RabbitMQ/Redis access) | SignalR hubs only (see §5) |

No browser, tenant, or external system ever connects to RabbitMQ or
Redis directly. Both are reachable only from the .NET API, the AI
service, and local Docker networking.

### 1.3 Message rules that apply to every message

- **Encoding:** UTF-8 JSON, `content-type: application/json`.
- **Delivery mode:** persistent (`delivery-mode: 2`) for every queue
  message. Exchanges and queues are durable; queues are not
  auto-deleted, not exclusive.
- **Size:** no message may exceed 1 MB. Large payloads (document text,
  report output) are stored in SQL Server / Qdrant and referenced by
  ID in the message — never embedded in full.
- **Headers (AMQP basic properties + headers):** `message-id`
  (the `eventId` / `commandId`, §3), `correlation-id`
  (`correlationId`), `timestamp` (Unix ms), `content-type`,
  `x-trace-id` (OpenTelemetry `traceId`). Custom headers must not
  carry secrets.
- **No secrets in messages:** no passwords, tokens, API keys,
  connection strings, or LLM system prompts containing secrets.
  References (IDs) only.
- **Language:** message payloads carry `language` (`ar` | `en`) only
  where a human-readable string is included (approval summaries,
  notifications). The language value is the organisation/user
  preference at creation time, as in `01-rest-api-contracts.md` §2.

---

## 2. RabbitMQ — exchanges, queues, routing keys

### 2.1 Exchanges

| Exchange | Type | Durable | Purpose |
|---|---|---|---|
| `nexus.events` | `topic` | yes | All domain events (execution, approval, document, knowledge, task, agent). Every event in §3 is published here. |
| `nexus.commands` | `topic` | yes | All commands (execution control, ingestion). Every command in §4 is published here. |
| `nexus.dlx` | `topic` | yes | Dead-letter exchange. Failed messages are routed here after retries are exhausted (see §6). No producer publishes to `nexus.dlx` directly. |

There are no other exchanges in v1. No fanout, direct, or headers
exchange is used — `topic` routing on the keys below is the whole
routing model.

### 2.2 Queues

| Queue | Bound to | Binding key(s) | Consumer | Purpose |
|---|---|---|---|---|
| `nexus.ai.execution-commands` | `nexus.commands` | `execution.start`, `execution.pause`, `execution.resume`, `execution.cancel`, `execution.retry`, `execution.approval_resumed` | AI service (LangGraph runner) | Start / control executions. One execution at a time per consumer instance for a given `executionId` (see §7). |
| `nexus.ai.ingestion-commands` | `nexus.commands` | `document.ingest` | Ingestion worker (AI service) | Extract / chunk / embed / index one document version. |
| `nexus.api.execution-events` | `nexus.events` | `execution.*`, `agent.failed` | .NET API (event handler) | Persist execution/step state to SQL Server, update token usage, push SignalR updates (see §5). |
| `nexus.api.approval-events` | `nexus.events` | `approval.*` | .NET API (event handler) | Persist approval state, start the 24-hour expiry handling, push SignalR updates. Approval *decisions* are REST (`POST .../approvals/{id}/decide`, `01-rest-api-contracts.md` §13.5), not messages. |
| `nexus.api.document-events` | `nexus.events` | `document.*`, `knowledge.asked` | .NET API (event handler) | Persist document status / chunk counts, push SignalR updates. |
| `nexus.api.task-events` | `nexus.events` | `task.*` | .NET API (event handler) | Persist tasks created/updated by executions. |
| `nexus.api.audit-events` | `nexus.events` | `execution.*`, `approval.*`, `document.*`, `knowledge.*`, `task.*`, `agent.failed` | .NET API (audit writer) | Append-only audit log (`01-rest-api-contracts.md` §14.2). Separate queue from the state handlers so a slow audit write never blocks state updates. |
| `nexus.api.notification-events` | `nexus.events` | `execution.completed`, `execution.failed`, `approval.requested`, `approval.expired`, `document.ingestion.completed`, `document.ingestion.failed` | .NET API (notification fan-out) | Push SignalR notifications to the right organisation group (see §5). |
| `nexus.dead-letter` | `nexus.dlx` | `#` | None in v1 (manual inspection only) | Holds poison messages after retries are exhausted. Nothing consumes it automatically in v1. |

Queue settings (all queues unless stated otherwise):

- Durable: yes. Exclusive: no. Auto-delete: no.
- `x-dead-letter-exchange: nexus.dlx` and
  `x-dead-letter-routing-key: <original-routing-key>` — the dead-letter
  routing key preserves the original routing key so the failure can be
  traced to its event/command type.
- `x-message-ttl`: none in v1 (no TTL on queues; expiry is handled by
  the approval 24-hour rule and execution timeouts in the domain, not
  by RabbitMQ TTL).
- `x-max-length`: none in v1. Queue depth is monitored (see §8), not
  capped by the broker.
- Prefetch (`basic.qos`): `1` per consumer channel for
  `nexus.ai.execution-commands` (one execution step at a time per
  channel, preserving per-execution order — §7); `10` for the
  `.NET API` event queues.

### 2.3 Routing keys — events (published to `nexus.events`)

Every event routing key is `<domain>.<entity>.<action>`. The full
fixed set in v1 is:

| Routing key | Published by | When |
|---|---|---|
| `execution.started` | .NET API | An execution is accepted (`202` from `POST .../workflows/{id}/execute`, `01-rest-api-contracts.md` §9.3) and queued |
| `execution.step.started` | AI service | A workflow step starts executing |
| `execution.step.completed` | AI service | A workflow step completes successfully |
| `execution.step.failed` | AI service | A workflow step fails (after its configured retries) |
| `execution.paused` | .NET API / AI service | An execution is paused (REST pause, §9.6 in `01-rest-api-contracts.md`) |
| `execution.resumed` | .NET API / AI service | A paused execution resumes |
| `execution.completed` | AI service | All steps finished successfully |
| `execution.failed` | AI service | Execution fails (step failure, limit exceeded, approval rejected/expired) |
| `execution.cancelled` | .NET API / AI service | An execution is cancelled |
| `execution.timed_out` | AI service | `maxExecutionTimeSeconds` exceeded |
| `execution.retried` | .NET API | A failed execution is retried (`POST .../executions/{id}/retry`) |
| `approval.requested` | .NET API / AI service | A step requiring approval blocks, or an email send requires approval — an approval is created (§13 in `01-rest-api-contracts.md`) |
| `approval.approved` | .NET API | An approval is decided `approve` |
| `approval.rejected` | .NET API | An approval is decided `reject` |
| `approval.modification_requested` | .NET API | An approval is decided `request_modification` |
| `approval.expired` | .NET API | An approval passes its 24-hour expiry undecided |
| `document.uploaded` | .NET API | A knowledge document is uploaded (`202`, §10.3 in `01-rest-api-contracts.md`) |
| `document.ingestion.started` | Ingestion worker | Extraction/chunking/embedding/indexing starts for a document version |
| `document.ingestion.completed` | Ingestion worker | A document version is indexed (`status: indexed`, chunk count known) |
| `document.ingestion.failed` | Ingestion worker | Ingestion fails for a document version (`status: failed`, error code in the payload) |
| `document.deleted` | .NET API | A knowledge document (all versions, chunks, vectors) is deleted |
| `knowledge.asked` | .NET API | A knowledge question is asked (`POST .../knowledge/ask`, §10.5 in `01-rest-api-contracts.md`) — published when the question is accepted, before the answer execution runs |
| `task.created` | .NET API / AI service | A task is created |
| `task.updated` | .NET API / AI service | A task is updated (status, assignee) |
| `task.completed` | .NET API | A task is marked `completed` |
| `agent.failed` | AI service | An agent fails outside a step context (e.g. agent initialisation / LLM unavailable before a step starts). Step-level agent failures are `execution.step.failed`, not this event |

Notes:

- The routing key is the event type. The `eventType` field in the
  envelope (§3) is always identical to the routing key.
- `execution.step.completed` / `execution.step.failed` are the only
  step-level events. There is no `execution.step.*` event for a step
  that is merely queued.
- `approval.*` events are published by the .NET API, which owns the
  approval record. The AI service never decides an approval.
- There is no `billing.*`, `user.*`, or `organization.*` event in v1.
  Those changes are recorded in the audit log via REST (§14.2 in
  `01-rest-api-contracts.md`), not published as events.

### 2.4 Routing keys — commands (published to `nexus.commands`)

| Routing key | Published by | Consumer queue | When |
|---|---|---|---|
| `execution.start` | .NET API | `nexus.ai.execution-commands` | `POST .../workflows/{id}/execute` accepted |
| `execution.pause` | .NET API | `nexus.ai.execution-commands` | `POST .../executions/{id}/pause` |
| `execution.resume` | .NET API | `nexus.ai.execution-commands` | `POST .../executions/{id}/resume` |
| `execution.cancel` | .NET API | `nexus.ai.execution-commands` | `POST .../executions/{id}/cancel` |
| `execution.retry` | .NET API | `nexus.ai.execution-commands` | `POST .../executions/{id}/retry` |
| `execution.approval_resumed` | .NET API | `nexus.ai.execution-commands` | An approval is decided `approve` or `request_modification` and the blocked execution must resume / re-run the step |
| `document.ingest` | .NET API | `nexus.ai.ingestion-commands` | A knowledge document is uploaded and must be processed |

A command is a request to do work, not a statement that work happened.
Commands are never published to `nexus.events`, and events are never
published to `nexus.commands`.

### 2.5 What is NOT a message

The following are REST-only and must not be re-implemented as
RabbitMQ messages:

- Approval decisions (`POST .../approvals/{id}/decide`) — REST, so the
  decision is validated, authorised (`approvals.decide`), and audited
  synchronously. The *result* is then published as
  `approval.approved` / `approval.rejected` /
  `approval.modification_requested`, plus the command
  `execution.approval_resumed` where applicable.
- Login / refresh / logout — REST only.
- Any `GET` — reads never go through RabbitMQ.

---

## 3. Event and command envelopes

### 3.1 Event envelope (all events on `nexus.events`)

```json
{
  "eventId": "9f8e7d6c-1111-2222-3333-444455556666",
  "eventType": "execution.step.completed",
  "version": 1,
  "timestamp": "2026-11-29T10:16:00.000Z",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "correlationId": "7a6b5c4d-2222-3333-4444-555566667777",
  "causationId": "8b7c6d5e-3333-4444-5555-666677778888",
  "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
  "actorId": "system",
  "actorType": "system",
  "data": { "...": "event-specific payload, see §3.3" }
}
```

| Field | Required | Meaning |
|---|---|---|
| `eventId` | yes | UUID, unique per event. The idempotency key for consumers (§7). Generated by the publisher. Never reused. |
| `eventType` | yes | Identical to the routing key (§2.3). |
| `version` | yes | Envelope version, `1` in v1. A breaking change to a `data` shape requires a new version. |
| `timestamp` | yes | ISO 8601 UTC, when the event happened (not when it was published). |
| `organizationId` | yes | Tenant the event belongs to. Every event has one. Consumers must check it. |
| `executionId` | when applicable | The execution the event is about. Present on all `execution.*` and `approval.*` events, and on `task.*` events that came from an execution. Absent on `document.*` events that are not tied to an execution. |
| `workflowId` | when applicable | Present on `execution.*` and `approval.*` events. |
| `userId` | when applicable | The user who started the execution / asked the question / created the task. Absent for system-initiated events. |
| `correlationId` | yes | UUID, shared across every message and log line for one logical operation (one execution, one upload, one approval flow). Set by the originator (the REST request that started the work) and copied unchanged by every later message. |
| `causationId` | no | `eventId` of the event/command that caused this event, where there is one (e.g. `execution.step.completed` caused by `execution.start`). Used for tracing, not for ordering. |
| `traceId` | no | OpenTelemetry trace ID, same value as `error.traceId` in `01-rest-api-contracts.md` §3.5. Present when tracing is enabled. |
| `actorId` / `actorType` | yes | Who/what caused the event: a user UUID (`actorType: "user"`) or the literal `"system"` (`actorType: "system"`). Same values as the audit log (`01-rest-api-contracts.md` §14.2). |
| `data` | yes | Event-specific payload (§3.3). Never contains secrets. |

### 3.2 Command envelope (all commands on `nexus.commands`)

```json
{
  "commandId": "1a2b3c4d-4444-5555-6666-777788889999",
  "commandType": "execution.start",
  "version": 1,
  "timestamp": "2026-11-29T10:15:30.000Z",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "correlationId": "7a6b5c4d-2222-3333-4444-555566667777",
  "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
  "idempotencyKey": "550e8400-e29b-41d4-a716-446655440000",
  "data": { "...": "command-specific payload, see §3.4" }
}
```

| Field | Required | Meaning |
|---|---|---|
| `commandId` | yes | UUID, unique per command. The idempotency key for the consumer (§7). |
| `commandType` | yes | Identical to the routing key (§2.4). |
| `version` | yes | `1` in v1. |
| `timestamp` | yes | ISO 8601 UTC, when the command was issued. |
| `organizationId` | yes | Tenant the command belongs to. |
| `executionId` | for `execution.*` commands | The execution to control. For `execution.start` it is the ID the REST layer already assigned (the `202` response returns this ID). |
| `workflowId` | for `execution.start` | The workflow to run. |
| `userId` | when applicable | The user who issued the REST request. |
| `correlationId` | yes | Same rule as §3.1. |
| `traceId` | no | Same rule as §3.1. |
| `idempotencyKey` | no | The REST `Idempotency-Key` header value, copied through when the REST call carried one (`01-rest-api-contracts.md` §3.8). The AI service must not execute the same `commandId` twice, and must not execute two different commands with the same `idempotencyKey` for the same execution. |
| `data` | yes | Command-specific payload (§3.4). |

### 3.3 Event payloads (`data`)

Only the fields listed here exist in v1. Consumers must ignore
unknown fields (forward compatibility) but must not require fields
not listed here.

#### `execution.started`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "workflowVersion": 1,
  "workflowName": "Weekly Knowledge Report",
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "status": "queued",
  "priority": "normal",
  "input": { "topic": "Q4 sales" }
}
```

`status` is the execution status after the event (`queued` here).
`input` is the execution input as submitted (no secrets).

#### `execution.step.started`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "stepId": "step-1",
  "stepName": "Research topic",
  "agentId": "b2c3d4e5-2222-3333-4444-555566667777",
  "agentType": "research",
  "status": "running",
  "attempt": 1,
  "startedAt": "2026-11-29T10:16:00.000Z"
}
```

#### `execution.step.completed`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "stepId": "step-1",
  "stepName": "Research topic",
  "agentId": "b2c3d4e5-2222-3333-4444-555566667777",
  "agentType": "research",
  "status": "completed",
  "attempt": 1,
  "startedAt": "2026-11-29T10:16:00.000Z",
  "completedAt": "2026-11-29T10:16:45.000Z",
  "output": { "summary": "Q4 sales rose 12%. ...", "sources": ["https://example.com/q4"] },
  "tokenUsage": { "promptTokens": 1200, "completionTokens": 800, "totalTokens": 2000 }
}
```

`output` is the step's structured output (as defined for the step in
the workflow). It may be large — if it exceeds the 1 MB message limit
(§1.3), the publisher stores it and sends
`{ "outputReference": "execution-output:<executionId>:<stepId>" }`
instead, and the consumer fetches it via the internal store. The
reference form is the only permitted alternative.

#### `execution.step.failed`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "stepId": "step-1",
  "stepName": "Research topic",
  "agentId": "b2c3d4e5-2222-3333-4444-555566667777",
  "agentType": "research",
  "status": "failed",
  "attempt": 2,
  "startedAt": "2026-11-29T10:16:00.000Z",
  "completedAt": "2026-11-29T10:17:00.000Z",
  "error": {
    "code": "agent_timeout",
    "message": "The Research agent did not respond within 300 seconds.",
    "details": "Timeout after 300s for model qwen2.5-coder:7b."
  },
  "tokenUsage": { "promptTokens": 1200, "completionTokens": 0, "totalTokens": 1200 }
}
```

Error `code` values: `step_failed`, `agent_timeout`,
`token_budget_exceeded`, `max_time_exceeded`,
`max_iterations_exceeded`, `approval_rejected`, `approval_expired`,
`tool_failed`, `llm_unavailable`, `cancelled` — the same set as
`01-rest-api-contracts.md` §9.2.

#### `execution.completed` / `execution.failed` / `execution.cancelled` / `execution.timed_out`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "status": "completed",
  "currentAgentType": "documentation",
  "output": { "report": "Q4 sales rose 12%. ..." },
  "tokenUsage": { "promptTokens": 5200, "completionTokens": 3100, "totalTokens": 8300 },
  "costEstimate": { "amount": 0, "currency": "USD", "basis": "local-compute" },
  "error": null,
  "startedAt": "2026-11-29T10:15:30.000Z",
  "completedAt": "2026-11-29T10:18:00.000Z"
}
```

For `execution.failed` / `execution.timed_out`, `error` is the
execution-level error object from `01-rest-api-contracts.md` §9.2
(`code`, `message`, `stepId`, `agentType`, `details`) and `output` is
`null`. `costEstimate` follows §9.2 (`0`, `"local-compute"` in v1).
For a Knowledge Assistant execution, `output` is the answer object
from `01-rest-api-contracts.md` §10.5 (`answer`, `language`,
`citations`, `tokenUsage`, `executionId`).

#### `execution.paused` / `execution.resumed` / `execution.retried`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "status": "paused",
  "reason": "Paused by user."
}
```

`reason` is present for `paused` and `cancelled` (user-supplied
`reason` from the REST call, if any); absent otherwise.

#### `approval.requested`

```json
{
  "approvalId": "e1f2a3b4-1111-2222-3333-444455556666",
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "stepId": "step-3",
  "stepName": "Review and send",
  "agentType": "reviewer",
  "status": "pending",
  "requestedAt": "2026-11-29T10:18:00.000Z",
  "expiresAt": "2026-11-30T10:18:00.000Z",
  "language": "ar",
  "payload": {
    "summary": "Send the Q4 sales report to the management mailing list.",
    "details": { "recipients": ["management@example.com"], "subject": "Q4 sales report" }
  }
}
```

`expiresAt` is always `requestedAt` + 24 hours in v1. `payload` is
the same shape as `01-rest-api-contracts.md` §13.2.

#### `approval.approved` / `approval.rejected` / `approval.modification_requested` / `approval.expired`

```json
{
  "approvalId": "e1f2a3b4-1111-2222-3333-444455556666",
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "stepId": "step-3",
  "status": "approved",
  "decision": "approve",
  "decidedBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "decidedAt": "2026-11-29T10:20:00.000Z",
  "comment": "Looks good — send it.",
  "modificationRequest": null
}
```

For `approval.expired`, `decision`, `decidedBy`, `decidedAt`, and
`comment` are `null` and `status` is `"expired"`. For
`approval.modification_requested`, `decision` is
`"request_modification"` and `modificationRequest` is
`{ "comment": "...", "requestedChanges": "..." }` (see
`01-rest-api-contracts.md` §13.2).

#### `document.uploaded`

```json
{
  "documentId": "e5f6a7b8-5555-6666-7777-888899990000",
  "fileName": "employee-handbook.pdf",
  "contentType": "application/pdf",
  "sizeBytes": 1048576,
  "language": "ar",
  "version": 1,
  "status": "uploaded",
  "uploadedBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6"
}
```

#### `document.ingestion.started` / `document.ingestion.completed` / `document.ingestion.failed`

```json
{
  "documentId": "e5f6a7b8-5555-6666-7777-888899990000",
  "fileName": "employee-handbook.pdf",
  "version": 1,
  "status": "indexed",
  "chunkCount": 42,
  "embeddingModel": "nomic-embed-text:latest",
  "startedAt": "2026-11-29T10:16:00.000Z",
  "completedAt": "2026-11-29T10:16:30.000Z",
  "error": null
}
```

For `document.ingestion.failed`, `status` is `"failed"`, `chunkCount`
is `null`, and `error` is
`{ "code": "extraction_failed", "message": "..." }` with `code` from
`01-rest-api-contracts.md` §10.1 (`extraction_failed`,
`chunking_failed`, `embedding_failed`, `indexing_failed`,
`unsupported_content`). `embeddingModel` is always
`nomic-embed-text:latest` in v1. Chunking is ~1000 tokens with ~200
overlap (see `01-rest-api-contracts.md` §10); the event does not
re-state the chunking parameters.

#### `document.deleted`

```json
{
  "documentId": "e5f6a7b8-5555-6666-7777-888899990000",
  "fileName": "employee-handbook.pdf",
  "deletedBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6"
}
```

#### `knowledge.asked`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "conversationId": "f6a7b8c9-6666-7777-8888-999900001111",
  "question": "What is the annual leave policy?",
  "language": "ar",
  "documentIds": ["e5f6a7b8-5555-6666-7777-888899990000"],
  "topK": 5,
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6"
}
```

#### `task.created` / `task.updated` / `task.completed`

```json
{
  "taskId": "d0e1f2a3-0000-1111-2222-333344445555",
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "title": "Review Q4 sales report draft",
  "status": "open",
  "priority": "high",
  "assigneeId": "3fa85f64-5717-4562-b3fc-2c963f66afa6"
}
```

`executionId` is `null` when the task did not come from an execution.

#### `agent.failed`

```json
{
  "agentId": "b2c3d4e5-2222-3333-4444-555566667777",
  "agentType": "research",
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "error": {
    "code": "llm_unavailable",
    "message": "Ollama did not respond on http://localhost:11434.",
    "details": "Connection refused."
  },
  "failedAt": "2026-11-29T10:16:00.000Z"
}
```

`executionId` is `null` when the failure is not tied to an execution.
Error `code` values are the same set as `execution.step.failed`
above.

### 3.4 Command payloads (`data`)

#### `execution.start`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "workflowVersion": 1,
  "workflow": {
    "name": "Weekly Knowledge Report",
    "mode": "sequential",
    "steps": [
      {
        "id": "step-1",
        "name": "Research topic",
        "agentId": "b2c3d4e5-2222-3333-4444-555566667777",
        "agentType": "research",
        "dependsOn": [],
        "input": { "topic": "{{input.topic}}" },
        "requiresApproval": false,
        "timeoutSeconds": 300,
        "maxRetries": 2
      }
    ],
    "limits": { "maxExecutionTimeSeconds": 3600, "maxIterations": 50 }
  },
  "input": { "topic": "Q4 sales" },
  "priority": "normal",
  "language": "ar"
}
```

The full workflow definition (at the executed version) is embedded so
the AI service never has to call back to the .NET API to fetch it.
`language` is the user's language for this execution.

#### `execution.pause` / `execution.resume` / `execution.cancel` / `execution.retry`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "reason": "No longer needed"
}
```

`reason` is present only for `execution.cancel` (user-supplied, if
any). `execution.retry` carries no `reason`; the AI service resumes
from the last checkpoint where possible (see
`01-rest-api-contracts.md` §9.9).

#### `execution.approval_resumed`

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "approvalId": "e1f2a3b4-1111-2222-3333-444455556666",
  "stepId": "step-3",
  "decision": "approve",
  "comment": "Looks good — send it.",
  "modificationRequest": null
}
```

`decision` is `approve` or `request_modification` only. A `reject`
never produces this command — the execution fails instead (see
`01-rest-api-contracts.md` §13.5).

#### `document.ingest`

```json
{
  "documentId": "e5f6a7b8-5555-6666-7777-888899990000",
  "fileName": "employee-handbook.pdf",
  "contentType": "application/pdf",
  "sizeBytes": 1048576,
  "language": "ar",
  "version": 1,
  "storageReference": "knowledge:e5f6a7b8-5555-6666-7777-888899990000:v1",
  "chunking": { "chunkTokens": 1000, "overlapTokens": 200 },
  "embeddingModel": "nomic-embed-text:latest"
}
```

`storageReference` is an opaque reference to where the uploaded file
is stored — the worker fetches the bytes from internal storage, never
from the message. Chunking is ~1000 tokens with ~200 overlap; the
numbers here are the configured values, not a per-document choice.

---

## 4. Redis

Redis (`localhost:6379`) is used for exactly four purposes in v1.
No other use is permitted without a contract change. Redis holds no
durable data: everything in Redis can be rebuilt from SQL Server
(except rate-limit counters, which are windowed and expire).

### 4.1 Cache

| Key pattern | Value | TTL | Purpose |
|---|---|---|---|
| `nexus:cache:org:{organizationId}:agents` | JSON array of agent summaries | 5 minutes | Cache the agent list for workflow validation |
| `nexus:cache:org:{organizationId}:workflows:{workflowId}` | JSON workflow definition (executed version) | 5 minutes | Cache the workflow definition used by `execution.start` |
| `nexus:cache:org:{organizationId}:knowledge:docs` | JSON array of indexed-document summaries | 5 minutes | Cache the document list for `knowledge.ask` scope checks |
| `nexus:cache:user:{userId}:permissions` | JSON array of permission strings | 5 minutes | Cache the JWT permission set for authorisation checks |

Rules:

- Keys are namespaced `nexus:cache:` and always include
  `organizationId` (or `userId`) — never a bare global key.
- Cache entries are invalidated on write (create/update/delete of the
  underlying resource deletes the key). TTL is a backstop, not the
  invalidation mechanism.
- A cache miss is never an error; the caller reads SQL Server.
- Cache values never contain secrets, file bytes, or full document text.

### 4.2 SignalR backplane

- Redis is the SignalR backplane (Redis backplane for ASP.NET Core
  SignalR), so a SignalR message published by any .NET API instance
  reaches clients connected to any instance.
- Backplane channel prefix: `nexus:signalr:` (the default Redis
  backplane prefix for this application; the exact internal channel
  names are managed by the SignalR Redis provider, not by application
  code).
- The backplane carries only the SignalR messages defined in §5.
  No application data is published to backplane channels directly.

### 4.3 Rate limiting

- Rate limiting is enforced by the .NET API using Redis counters
  (fixed-window counters in v1).
- Key pattern: `nexus:ratelimit:{scope}:{key}:{window}` where `scope`
  is `user` or `org`, `key` is the user/organisation ID, and `window`
  is the window start (Unix seconds, aligned to the window size).
  Example: `nexus:ratelimit:user:3fa85f64-...:1764312000`.
- Endpoint-specific limits use a suffix:
  `nexus:ratelimit:{scope}:{key}:{endpoint}:{window}`, e.g.
  `nexus:ratelimit:user:<userId>:knowledge.ask:<window>`.
- TTL equals the window length. Counters expire automatically.
- When a limit is exceeded the API returns `429` `rate_limited` with
  a `Retry-After` header (`01-rest-api-contracts.md` §3.4). The exact
  limit values are configuration, not contract.

### 4.4 Idempotency and distributed locks

| Key pattern | Value | TTL | Purpose |
|---|---|---|---|
| `nexus:idempotency:{userId}:{organizationId}:{path}:{key}` | JSON of the original response (status + body) | 24 hours | Replay for REST `Idempotency-Key` (`01-rest-api-contracts.md` §3.8). `{path}` is the endpoint path with IDs normalised, e.g. `workflows-execute`. |
| `nexus:lock:execution:{executionId}` | Owner token (UUID) | 30 seconds, renewed while held | Distributed lock so only one consumer processes commands for one execution at a time (see §7). |
| `nexus:dedup:event:{eventId}` | `1` | 24 hours | Consumer-side deduplication marker for events (§7). Set when an event is first processed. |
| `nexus:dedup:command:{commandId}` | `1` | 24 hours | Consumer-side deduplication marker for commands (§7). |

Rules:

- Locks are always acquired with `SET ... NX PX <ttl>` and released
  only by the owner token (compare-and-delete). A lock is never held
  across an LLM call — it guards the *dispatch* of a command, not the
  whole execution.
- Idempotency keys are scoped per user + organisation + endpoint, as
  in `01-rest-api-contracts.md` §3.8. A key for one endpoint never
  replays a response for another.

---

## 5. SignalR

SignalR is served by the .NET API on `http://localhost:5000`. The
Angular frontend connects to SignalR; it never connects to RabbitMQ
or Redis. Authentication is the same JWT as REST (`Authorization:
Bearer <access-token>`, negotiated via the SignalR access-token
provider). Tenancy is derived from the JWT, as in REST.

### 5.1 Hubs

| Hub | URL | Purpose |
|---|---|---|
| `ExecutionHub` | `http://localhost:5000/hubs/executions` | Execution status and step updates for executions the client is following |
| `ApprovalHub` | `http://localhost:5000/hubs/approvals` | Approval requested / decided / expired notifications for approvers |
| `NotificationHub` | `http://localhost:5000/hubs/notifications` | General organisation notifications (document ingestion completed/failed, execution completed/failed) |

A client connects to the hubs it needs; connecting to all three is
the normal case for the Angular shell. Hub URLs are fixed in v1.

### 5.2 Groups

| Group name | Members | How joined |
|---|---|---|
| `org:{organizationId}` | All connected users of the organisation | Automatic on connect (from the JWT `organizationId`). A client is never added to another organisation's group. |
| `execution:{executionId}` | Users following one execution | Client calls `join_execution` (§5.3). The server checks the execution belongs to the caller's organisation. |
| `approvals:{organizationId}` | Approvers (Owner/Admin) of the organisation | Automatic on connect for users with `approvals.decide`. Other users are not added. |

Groups are server-managed. A client cannot join a group by name
directly — it calls the server methods in §5.3 and the server decides.

### 5.3 Server methods (client → server)

| Method | Arguments | Returns | Notes |
|---|---|---|---|
| `join_execution` | `{ "executionId": "d4e5f6a7-..." }` | `{ "joined": true, "executionId": "..." }` | Adds the connection to `execution:{executionId}`. `404` equivalent: the server sends an error to the caller (`execution_not_found`) if the execution is not in the caller's organisation. |
| `leave_execution` | `{ "executionId": "d4e5f6a7-..." }` | `{ "left": true, "executionId": "..." }` | Removes the connection from the group. |
| `join_organization` | — (no arguments) | `{ "joined": true, "organizationId": "..." }` | Re-asserts membership of `org:{organizationId}` after a reconnect. Normally unnecessary (automatic on connect). |
| `leave_organization` | — | `{ "left": true }` | Removes the connection from the organisation group. Used on logout. |

There are no other server methods in v1. In particular, there is no
server method that starts, pauses, cancels, or decides anything —
those are REST calls (`01-rest-api-contracts.md`).

### 5.4 Client methods (server → client)

The method name is the event name, identical to the RabbitMQ routing
key / `eventType` where one exists. The payload is the same `data`
object as §3.3, wrapped in the same envelope fields that apply
(`eventId`, `eventType`, `timestamp`, `organizationId`,
`executionId`, `correlationId`).

| Client method | Hub | Sent to | Payload (`data`) |
|---|---|---|---|
| `execution.status_changed` | `ExecutionHub` | `execution:{executionId}` + `org:{organizationId}` | Execution status summary: `{ "executionId", "workflowId", "status", "currentAgentType", "currentStepId", "updatedAt" }`. Sent on every status transition (`queued` → `running` → `waiting_approval` → `completed`, etc.). Status values are those in `01-rest-api-contracts.md` §9.1. |
| `execution.step_completed` | `ExecutionHub` | `execution:{executionId}` | `execution.step.completed` `data` (§3.3). |
| `execution.step_failed` | `ExecutionHub` | `execution:{executionId}` | `execution.step.failed` `data` (§3.3). |
| `execution.completed` | `ExecutionHub`, `NotificationHub` | `execution:{executionId}` (ExecutionHub) + `org:{organizationId}` (NotificationHub) | `execution.completed` `data` (§3.3). For a Knowledge Assistant execution this carries the answer object (`answer`, `citations`, …) — see `01-rest-api-contracts.md` §10.5. |
| `execution.failed` | `ExecutionHub`, `NotificationHub` | As `execution.completed` | `execution.failed` `data` (§3.3). |
| `approval.requested` | `ApprovalHub` | `approvals:{organizationId}` | `approval.requested` `data` (§3.3). |
| `approval.decided` | `ApprovalHub` | `approvals:{organizationId}` + `execution:{executionId}` | `{ "approvalId", "executionId", "stepId", "status", "decision", "decidedBy", "decidedAt", "comment" }` — one method for all three decisions (`approve`/`reject`/`request_modification`); `status` distinguishes them (`approved`/`rejected`/`changes_requested`). |
| `approval.expired` | `ApprovalHub` | `approvals:{organizationId}` + `execution:{executionId}` | `approval.expired` `data` (§3.3). |
| `document.ingestion_completed` | `NotificationHub` | `org:{organizationId}` | `document.ingestion.completed` `data` (§3.3). |
| `document.ingestion_failed` | `NotificationHub` | `org:{organizationId}` | `document.ingestion.failed` `data` (§3.3). |

Notes:

- `execution.status_changed` is a SignalR-only method name — it has
  no RabbitMQ routing key. It is a summary of the `execution.*`
  events, sent so the UI can update a list without re-fetching.
  Its `status` values are the same execution statuses as
  `01-rest-api-contracts.md` §9.1.
- `approval.decided` is also SignalR-only as a single method (the
  RabbitMQ side has three separate events: `approval.approved`,
  `approval.rejected`, `approval.modification_requested`).
- Client methods are fire-and-forget from the server's side: the
  server does not wait for an acknowledgement. If a client misses a
  message (disconnect), it re-fetches state via REST on reconnect.
  SignalR is a notification channel, never the system of record —
  SQL Server is.
- All payloads are organisation-scoped. A client receives only
  messages for its own `organizationId`, enforced by group
  membership (§5.2).

### 5.5 Connection behaviour

- Reconnect: clients use automatic reconnect with back-off. On
  reconnect the client re-joins its execution groups via
  `join_execution` (the server does not persist group membership
  across a dropped connection beyond the connection lifetime).
- On reconnect the client must re-fetch the executions/approvals it
  displays via REST (`GET .../executions/{id}`,
  `GET .../approvals`), because messages sent while it was
  disconnected are not replayed.
- Heartbeat/keep-alive is the SignalR default. No custom ping method
  is defined in v1.

---

## 6. Retry and dead-letter policy

### 6.1 Consumer retries (RabbitMQ)

| Queue | Max delivery attempts | Back-off | After exhaustion |
|---|---|---|---|
| `nexus.ai.execution-commands` | 3 | Exponential: 5s, 30s, 120s (delayed requeue via `x-delay` — see note) | Dead-letter to `nexus.dlx` with routing key `execution.*` (original key preserved) |
| `nexus.ai.ingestion-commands` | 3 | Exponential: 5s, 30s, 120s | Dead-letter to `nexus.dlx` |
| `nexus.api.*` (all .NET API event queues) | 5 | Exponential: 1s, 5s, 15s, 60s, 120s | Dead-letter to `nexus.dlx` |

Notes:

- "Attempts" counts deliveries, including the first. A message that
  fails its 3rd (or 5th) delivery is dead-lettered, not requeued.
- Delayed requeue in v1 is by republishing with a delay (RabbitMQ
  delayed-message handling is configuration, not contract — the
  contract is only the delays and the attempt counts above).
  A consumer must never busy-loop requeue with no delay.
- A `nack(requeue: false)` on a poison message (e.g. malformed JSON
  that will never parse, or an `organizationId` that does not exist)
  dead-letters immediately — it does not consume retries.
- Retrying a command must be safe: commands are idempotent (§7), so a
  redelivered `execution.start` with the same `commandId` must not
  start a second execution.

### 6.2 What retry means per failure type

| Failure | Retry? | Why |
|---|---|---|
| Transient dependency failure (SQL Server / Redis / Ollama / Qdrant briefly unavailable) | Yes, per §6.1 | The work can succeed on a later attempt |
| LLM timeout within a step | Handled inside the step by `maxRetries` on the agent/workflow step (`01-rest-api-contracts.md` §6.1, §8.1) — not by RabbitMQ redelivery | Redelivering the whole command would restart the step from scratch and lose the checkpoint |
| Validation failure (unknown agent, unknown workflow, bad payload) | No — dead-letter immediately | Retrying cannot fix it |
| Malformed JSON / missing required envelope field | No — dead-letter immediately | Poison message |
| Approval expired while waiting | No retry — the execution fails with `approval_expired` | The 24-hour expiry is a domain rule, not a transient failure |

### 6.3 Dead-letter handling

- `nexus.dead-letter` (bound to `nexus.dlx` with `#`) holds every
  dead-lettered message. Nothing consumes it automatically in v1.
- Each dead-lettered message keeps its original routing key
  (via `x-dead-letter-routing-key`), its original `eventId` /
  `commandId`, and gains the `x-death` header (count + original queue)
  added by RabbitMQ.
- Dead-lettered messages are inspected manually (RabbitMQ management
  UI on `15672`). There is no automatic replay endpoint in v1.
  Replaying a dead-lettered message is a manual operation and must
  respect idempotency (§7) — replaying an already-processed
  `eventId` must be a no-op.

---

## 7. Ordering and idempotency for consumers

### 7.1 Ordering

- RabbitMQ does not guarantee global ordering. The contract
  guarantees **per-execution ordering only**, and only for messages
  about the same `executionId`:
  - The AI service processes commands for one `executionId`
    sequentially (prefetch `1` per channel on
    `nexus.ai.execution-commands`, §2.2, plus the
    `nexus:lock:execution:{executionId}` Redis lock, §4.4).
  - Step events for one execution are published in step order by the
    single LangGraph runner for that execution. Two different
    executions have no ordering relationship.
  - Consumers must not assume ordering across executions, across
    organisations, or across event types (e.g. a
    `document.ingestion.completed` may arrive before an earlier
    `document.ingestion.started` if the latter was delayed — consumers
    must handle this by comparing `timestamp` / status, not arrival order).
- Out-of-order step events for the same execution are resolved by
  `timestamp` and by the step's `attempt` number: a step event with
  an older `timestamp` than the stored step state is ignored (the
  stored state wins).

### 7.2 Idempotency — consumers

Every consumer must be idempotent. The mechanism is the same for
events and commands:

1. **Deduplication key:** `eventId` (events) or `commandId`
   (commands). Before processing, the consumer checks
   `nexus:dedup:event:{eventId}` / `nexus:dedup:command:{commandId}`
   in Redis (§4.4). If the key exists, the message is acknowledged
   and dropped (already processed). If not, the consumer processes
   it and sets the key (TTL 24 hours) **in the same logical step as
   the state change** — where the store supports it, atomically with
   the state write; otherwise the key is set immediately after the
   state write succeeds, and a crash between the two is resolved by
   the state write itself being idempotent (see rule 2).
2. **State writes are idempotent:** processing the same event twice
   must produce the same stored state. Concretely: execution/step
   status transitions only move forward (a `completed` step is never
   overwritten by a `running` event for the same attempt); token
   usage is set from the event's absolute values, never incremented
   by re-applying the same event; document status moves
   `uploaded → processing → indexed` (or `failed`) and never
   backwards; an approval decision is recorded once (a second
   decision is a `409` in REST and a no-op as an event).
3. **REST idempotency is separate but consistent:** the REST
   `Idempotency-Key` replay (§3.8 in `01-rest-api-contracts.md`,
   Redis key `nexus:idempotency:...` in §4.4) and the messaging
   `commandId` / `eventId` dedup are two layers for the same
   guarantee. A retried REST call replays the same `commandId`
   (copied through as `idempotencyKey`, §3.2), so the AI service
   sees the same command twice and drops the second.

### 7.3 At-least-once delivery

- Delivery is **at-least-once**: a message may be delivered more
  than once (redelivery after a consumer crash, retry, or RabbitMQ
  restart). Consumers must assume duplicates will happen.
- There is no exactly-once delivery in v1. Exactly-once *effect*
  is achieved by §7.2 (idempotent consumers), not by the broker.
- A consumer must acknowledge (`ack`) a message **only after** its
  state change (and dedup marker) has been durably stored. Acking
  before storing risks losing the work on a crash.

---

## 8. Monitoring of messaging

What is monitored (the mechanism is implementation detail; the
contract is that these signals exist and are visible to an operator
on the local machine):

| Signal | Source | Alert condition (operator judgement) |
|---|---|---|
| Queue depth per queue (§2.2) | RabbitMQ management (`15672`) | Sustained growth with no consumption — a stuck consumer |
| Dead-letter queue depth (`nexus.dead-letter`) | RabbitMQ management | Any message present — a poison message needs inspection (§6.3) |
| Consumer lag / unacked count | RabbitMQ management | Unacked messages growing — a consumer is processing but not finishing |
| Redis memory / key count | Redis | Unexpected growth — a cache or dedup key leak |
| SignalR connection count per hub (§5.1) | .NET API monitoring (`GET .../monitoring/health`, `01-rest-api-contracts.md` §14.5) | Connection count drops to zero while the API is up — a hub failure |
| Event publish failures | .NET API / AI service structured logs (with `correlationId`) | Any publish failure — the publisher must log it and, for commands, return `503` `service_unavailable` on the originating REST call where the command had not yet been accepted |

Health reporting: `GET .../monitoring/health`
(`01-rest-api-contracts.md` §14.5) reports `rabbitMq`, `redis`,
`ollama`, `qdrant`, `sqlServer`, and `aiService` as `healthy` /
`degraded` / `unhealthy`. A RabbitMQ or Redis outage makes the
health status at least `degraded`; the API must not report `healthy`
while its broker or cache is unreachable.

---

## 9. Message index

### 9.1 Events (exchange `nexus.events`)

`execution.started`, `execution.step.started`,
`execution.step.completed`, `execution.step.failed`,
`execution.paused`, `execution.resumed`, `execution.completed`,
`execution.failed`, `execution.cancelled`, `execution.timed_out`,
`execution.retried`, `approval.requested`, `approval.approved`,
`approval.rejected`, `approval.modification_requested`,
`approval.expired`, `document.uploaded`,
`document.ingestion.started`, `document.ingestion.completed`,
`document.ingestion.failed`, `document.deleted`, `knowledge.asked`,
`task.created`, `task.updated`, `task.completed`, `agent.failed`.

### 9.2 Commands (exchange `nexus.commands`)

`execution.start`, `execution.pause`, `execution.resume`,
`execution.cancel`, `execution.retry`, `execution.approval_resumed`,
`document.ingest`.

### 9.3 SignalR client methods

`execution.status_changed`, `execution.step_completed`,
`execution.step_failed`, `execution.completed`, `execution.failed`,
`approval.requested`, `approval.decided`, `approval.expired`,
`document.ingestion_completed`, `document.ingestion_failed`.

### 9.4 SignalR server methods

`join_execution`, `leave_execution`, `join_organization`,
`leave_organization`.

### 9.5 Redis key patterns

`nexus:cache:org:{organizationId}:agents`,
`nexus:cache:org:{organizationId}:workflows:{workflowId}`,
`nexus:cache:org:{organizationId}:knowledge:docs`,
`nexus:cache:user:{userId}:permissions`,
`nexus:ratelimit:{scope}:{key}:{window}`,
`nexus:ratelimit:{scope}:{key}:{endpoint}:{window}`,
`nexus:idempotency:{userId}:{organizationId}:{path}:{key}`,
`nexus:lock:execution:{executionId}`,
`nexus:dedup:event:{eventId}`, `nexus:dedup:command:{commandId}`.
SignalR backplane prefix: `nexus:signalr:`.

## 10. Cross-references

- REST API (the endpoints that publish these commands/events and
  consume their results): `01-rest-api-contracts.md`. Status values,
  error codes, IDs, and field names are identical in both files.
- In particular: execution statuses (§9.1), step statuses and error
  codes (§9.2), approval rules and 24-hour expiry (§13), knowledge
  ingestion and chunking (§10), token usage and `costEstimate`
  (`0`, `"local-compute"`) (§9.2), and the audit-log actions (§14.2)
  are defined in `01-rest-api-contracts.md` and used unchanged here.

## 11. Open items (decisions still needed — not part of this contract)

1. Exact retry delays if the delayed-requeue mechanism changes
   (the attempt counts and delays in §6.1 are the contract; the
   mechanism is not).
2. Whether a separate ingestion service is split out of the AI
   service (in v1 it is part of the AI service, §1.2).
3. Automatic replay tooling for `nexus.dead-letter` (manual
   inspection only in v1, §6.3).
4. Whether SignalR scale-out beyond one .NET API instance is needed
   (the Redis backplane in §4.2 already supports it; the decision is
   whether to run more than one instance locally).
5. Retention periods for dead-lettered messages and Redis dedup keys
   beyond the 24-hour TTLs in §4.4.

> None of the above may be invented by implementers. Each needs a
> locked decision before implementation.
