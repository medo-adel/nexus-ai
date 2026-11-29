# NEXUS AI — REST API Contracts (v1)

> **Status:** Phase 1 documentation only. **No code, no build, no implementation.**
> Nothing in this document is built, deployed, or tested. It is the contract
> that Phase 2+ implementation must follow.
>
> **Source of truth:** the locked decisions in the Phase 1 brief. Where this
> document and any other Phase 1 document disagree, the locked decisions win
> and this document must be corrected — not the other way round.

## 1. Scope and principles

| Item | Decision |
|---|---|
| Product | NEXUS AI — Autonomous Multi-Agent Business Operating System, multi-tenant SaaS sold to other companies |
| Public API | **ASP.NET Core Web API (.NET 10) on `http://localhost:5000` only** |
| Internal AI service | Python / FastAPI / LangGraph on `http://localhost:8000` — **internal-only, never exposed to browsers or tenants directly**. Called only by the .NET API. No REST contract for it is published here. |
| Frontend | Angular (latest stable) on `http://localhost:4200`, calls the .NET API only |
| Architecture | Clean Architecture, CQRS with MediatR, EF Core, SQL Server, Redis, RabbitMQ, SignalR |
| Auth | JWT access token + refresh-token rotation, RBAC + permission-based authorisation |
| Language | Arabic and English, per-organisation + per-user override. **Default: Arabic (`ar`)** |
| LLM | Local Ollama only: embeddings `nomic-embed-text:latest`, generation `qwen2.5-coder:7b` (swappable by configuration; future general model e.g. `qwen2.5:14b-instruct` or `qwen3:8b`). No per-token vendor billing — cost is local compute; token/time usage is still tracked |
| Vector DB | Qdrant in Docker (`6333`/`6334`), strict per-organisation filtering |
| Tenancy | Shared database, shared schema. `organizationId` on every tenant row + EF Core query filters. A client must never be able to supply another organisation's ID and read its data — tenancy is derived from the JWT, never trusted from a request body or header alone |
| First use case | Company Knowledge Assistant: upload documents, ask a question, answer with citations + report |

### 1.1 Local ports (locked)

| Service | Port |
|---|---|
| SQL Server | `1433` |
| Redis | `6379` |
| RabbitMQ | `5672` (AMQP), `15672` (management) |
| Qdrant | `6333` (HTTP), `6334` (gRPC) |
| Ollama | `11434` |
| .NET API (public) | `5000` |
| AI service (internal only) | `8000` |
| Angular | `4200` |

### 1.2 Modules covered

Identity, Organizations, Agents, Workflows, Tasks, Knowledge, Approvals,
Monitoring, Billing. Every endpoint below belongs to one of these modules.
Tool use is exposed through Agents / Workflows / Tasks, not as a standalone
public tool-execution API — the LLM never gets arbitrary code/SQL execution
against production, and the only first-phase tools are Web Search, Email,
and Database (read-only).

### 1.3 What this document does NOT define

- The internal .NET ↔ AI-service contract on port `8000` (internal only).
- Any Ollama, Qdrant, RabbitMQ, or Redis wire protocol beyond what the
  .NET API exposes (see `02-messaging-contracts.md` for messaging).
- SDKs, webhooks for tenants, or a public developer API for third parties.
  Those are out of scope for v1.

---

## 2. Base URL, versioning, and content

- **Base URL (local):** `http://localhost:5000/api/v1`
- **Versioning:** URL versioning, `/api/v1/...`. v1 is the only version.
  Breaking changes require a new version (`/api/v2/...`); v1 contracts are
  never silently changed. Additive, backwards-compatible fields may be added
  to responses without a version bump.
- **Content type:** `application/json; charset=utf-8` for request and
  response bodies, unless an endpoint explicitly says otherwise
  (multipart upload for knowledge files).
- **IDs:** UUIDs (v4/v7), lowercase, hyphenated, e.g.
  `"3fa85f64-5717-4562-b3fc-2c963f66afa6"`.
- **Timestamps:** ISO 8601 UTC, e.g. `"2026-11-29T10:15:30.000Z"`.
- **Money:** Billing amounts are decimal numbers with ISO 4217 currency
  codes (e.g. `"USD"`). No billing amounts are charged by this API in
  Phase 1 — see §15.
- **Language:** `Accept-Language: ar` or `en`. If absent, the user's stored
  preference applies; if none, the organisation default applies; the
  organisation default is Arabic. Error `message` text follows this
  resolution; error `code` values are language-independent and never
  translated.
- **Trailing slashes:** not significant; `/api/v1/agents` and
  `/api/v1/agents/` are the same resource.

---

## 3. Authentication and authorisation

### 3.1 Token model

- `Authorization: Bearer <access-token>` on every endpoint except the
  login / refresh / password-reset endpoints listed in §4.
- Access token: short-lived JWT. Carries `userId`, `organizationId`,
  `email`, `roles`, and `permissions` (the permission strings in §3.3).
  The `organizationId` in the token is the tenant context for the request.
- Refresh token: opaque, stored server-side (hashed), **rotated on every
  use**. Reuse of an already-rotated refresh token invalidates the whole
  refresh-token family for that user (revokes all sessions for that user)
  and returns `401`.
- Logout revokes the presented refresh token. Logout-all revokes every
  refresh token for the user.
- Tokens are never accepted in a query string. Secrets are never placed in
  prompts, logs, or LLM inputs.

### 3.2 Tenant context

- For organisation-scoped endpoints the path contains
  `/organizations/{organizationId}/...`.
- The `{organizationId}` in the path **must equal** the `organizationId`
  in the JWT, except for platform-level administration endpoints (none in
  v1, except organisation creation — see §5). A mismatch returns `403`
  `forbidden` (never `404`, to avoid leaking existence — see §3.5).
- The client must not send an `X-Organization-Id` header. If one is sent
  it is ignored. Tenancy is never taken from a header or body field.

### 3.3 Roles and permissions

Roles are per-organisation. A user has one role per organisation.

| Role | Description |
|---|---|
| `Owner` | Organisation owner. All permissions in the organisation. Single approver by default for human-in-the-loop approvals (see §13). |
| `Admin` | Organisation administrator. All permissions except deleting the organisation and transferring ownership. |
| `Member` | Can run workflows, ask the Knowledge Assistant, upload knowledge, manage own tasks. Cannot manage agents, users, or billing. |
| `Viewer` | Read-only. Can view executions, knowledge answers, and monitoring. Cannot start executions, upload, approve, or change anything. |

Permission strings use `<module>.<action>`. An endpoint lists the
permission it requires; `Owner` and `Admin` hold all permissions in their
organisation unless a permission is explicitly Owner-only.

| Module | Permissions |
|---|---|
| Identity / users | `users.read`, `users.create`, `users.update`, `users.delete`, `users.invite`, `roles.read`, `roles.assign` |
| Organizations | `organizations.read`, `organizations.update`, `organizations.delete` (Owner only), `organizations.settings.update` |
| Agents | `agents.read`, `agents.create`, `agents.update`, `agents.delete`, `agents.configure` |
| Workflows | `workflows.read`, `workflows.create`, `workflows.update`, `workflows.delete`, `workflows.execute`, `workflows.cancel` |
| Executions | `executions.read`, `executions.cancel`, `executions.retry` |
| Tasks | `tasks.read`, `tasks.create`, `tasks.update`, `tasks.delete`, `tasks.assign` |
| Knowledge | `knowledge.read`, `knowledge.upload`, `knowledge.delete`, `knowledge.ask`, `knowledge.versions.read` |
| Memory | `memory.read`, `memory.delete` |
| Tools | `tools.read`, `tools.configure` |
| Approvals | `approvals.read`, `approvals.decide` |
| Monitoring | `monitoring.read` |
| Billing | `billing.read`, `billing.update` |

A request with a valid token but without the required permission returns
`403` with code `forbidden`. A request with no/invalid token returns `401`
with code `unauthorized`.

### 3.4 Rate limiting

- Applied per user + per organisation (see `02-messaging-contracts.md`
  §4 for the Redis implementation). Limits are not part of the v1 contract
  values — the contract is only the **behaviour**: when exceeded, `429`
  with code `rate_limited` and a `Retry-After` header (seconds).
- Knowledge-ask and execution-start endpoints have stricter limits than
  read endpoints. The exact limits are configuration, not contract.

### 3.5 Error envelope (all endpoints)

Every error uses HTTP status + this body. No endpoint returns a bare
string, HTML, or a different error shape.

```json
{
  "error": {
    "code": "validation_failed",
    "message": "The request failed validation.",
    "details": [
      { "field": "name", "message": "Name is required.", "code": "required" }
    ],
    "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
    "timestamp": "2026-11-29T10:15:30.000Z"
  }
}
```

| Field | Meaning |
|---|---|
| `error.code` | Stable, machine-readable, language-independent (see §3.6) |
| `error.message` | Human-readable, localised per §2 (`Accept-Language`) |
| `error.details` | Optional per-field errors (validation) or extra context |
| `error.traceId` | OpenTelemetry trace ID, present when tracing is enabled |
| `error.timestamp` | UTC time the error was produced |

Success responses do **not** wrap in an envelope, except list responses
(see §3.7). A single-resource `GET` returns the resource object directly.
A `POST` that creates a resource returns `201` + the resource, plus a
`Location` header. A `DELETE` that succeeds returns `204` with no body.

### 3.6 Error codes

| HTTP | `code` | Meaning |
|---|---|---|
| 400 | `validation_failed` | Request body / query failed FluentValidation |
| 400 | `invalid_request` | Malformed JSON, missing required field not covered by validation, bad enum value |
| 401 | `unauthorized` | Missing, expired, or invalid access token |
| 401 | `refresh_token_invalid` | Refresh token unknown, expired, or already rotated (reuse) |
| 403 | `forbidden` | Authenticated but lacks permission, or organisation mismatch |
| 404 | `not_found` | Resource does not exist **in the caller's organisation** |
| 409 | `conflict` | State conflict, e.g. duplicate name/email, execution already finished, approval already decided |
| 409 | `idempotency_conflict` | Same `Idempotency-Key` reused with a different request body (see §3.8) |
| 410 | `approval_expired` | Approval is past its 24-hour expiry |
| 413 | `file_too_large` | Knowledge file exceeds 50 MB |
| 415 | `unsupported_media_type` | Knowledge file type not in PDF / DOCX / TXT / Markdown / CSV |
| 422 | `unprocessable` | Semantically invalid, e.g. workflow references a disabled agent, knowledge ask with no indexed documents |
| 429 | `rate_limited` | Rate limit exceeded; honour `Retry-After` |
| 500 | `internal_error` | Unexpected server error; no internal details leaked |
| 503 | `service_unavailable` | A required dependency (SQL Server, Redis, RabbitMQ, Ollama, Qdrant) is unavailable |

Notes:

- `404` is returned for a resource in another organisation exactly as for
  a non-existent resource — existence must not leak across tenants.
- Validation errors return `400` with one `details` entry per failing
  field. `details[].field` uses the JSON property name.
- LLM / agent failures inside an execution are **not** HTTP 500s on the
  start-execution call. Starting an execution is asynchronous: the API
  accepts the request (`202`, see §9) and the failure is recorded on the
  execution itself and published as an event (see
  `02-messaging-contracts.md`).

### 3.7 Pagination, filtering, sorting

All list endpoints accept the same query parameters and return the same
envelope. No list endpoint returns an unbounded array.

Query parameters:

| Parameter | Type | Default | Rule |
|---|---|---|---|
| `page` | integer | `1` | `>= 1` |
| `pageSize` | integer | `20` | `1–100`; above 100 is clamped to 100, not an error |
| `sort` | string | resource default | `<field>:asc` or `<field>:desc`, e.g. `createdAt:desc`. Multiple sorts: comma-separated, e.g. `status:asc,createdAt:desc` |
| `filter` | string | — | Per-resource filters, see each list endpoint. Format: `field:value` pairs, comma-separated, e.g. `status:running,agentType:research` |
| `search` | string | — | Free-text search on the resource's searchable fields (name/title where stated) |
| `from` / `to` | ISO 8601 date-time | — | Inclusive range filter on `createdAt`, where stated |

Response envelope:

```json
{
  "items": [ { "...": "resource" } ],
  "page": 1,
  "pageSize": 20,
  "totalItems": 57,
  "totalPages": 3,
  "hasNextPage": true,
  "hasPreviousPage": false
}
```

### 3.8 Idempotency

Retryable `POST` endpoints (marked `Idempotency-Key: yes` below) accept
an optional `Idempotency-Key` header (client-generated UUID).

- Same key + same request body → the original response is replayed
  (same status, same body, same resource ID). No duplicate side effect.
- Same key + different body → `409` `idempotency_conflict`.
- Keys are scoped per user + per organisation + per endpoint path.
- Keys are retained for at least 24 hours. After expiry a retry is
  treated as a new request.
- `GET`, `PUT`, `PATCH`, and `DELETE` are idempotent by definition and do
  not use the header. `PUT` is a full replacement; `PATCH` is a partial
  update (JSON Merge Patch semantics: only present fields change).

---

## 4. Identity — Auth

Base: `/api/v1/auth`. No JWT required unless stated.

### 4.1 `POST /api/v1/auth/login`

Auth: none. `Idempotency-Key: no`. Rate-limited (stricter than reads).

Request:

```json
{
  "email": "mohamed@example.com",
  "password": "••••••••"
}
```

Response `200`:

```json
{
  "accessToken": "eyJhbGciOi...",
  "accessTokenExpiresAt": "2026-11-29T10:30:30.000Z",
  "refreshToken": "opaque-refresh-token",
  "refreshTokenExpiresAt": "2026-12-29T10:15:30.000Z",
  "user": {
    "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "email": "mohamed@example.com",
    "fullName": "Mohamed",
    "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
    "role": "Owner",
    "language": "ar",
    "createdAt": "2026-11-29T09:00:00.000Z"
  }
}
```

Errors: `400` `validation_failed`, `401` `unauthorized` (wrong
email/password — same code/message for unknown email as for wrong
password, to avoid user enumeration), `429` `rate_limited`.

> The refresh token in the response is the only place it is ever shown.
> It is stored hashed server-side and must never be logged.

### 4.2 `POST /api/v1/auth/refresh`

Auth: none (refresh token in body). `Idempotency-Key: no`.

Request:

```json
{ "refreshToken": "opaque-refresh-token" }
```

Response `200`: same shape as login, with a **new** access token and a
**new** refresh token (rotation). The old refresh token is invalidated.

Errors: `401` `refresh_token_invalid` (including reuse of a rotated
token — this revokes the whole family, see §3.1).

### 4.3 `POST /api/v1/auth/logout`

Auth: JWT. Request: `{ "refreshToken": "opaque-refresh-token" }`.
Response `204`. Revokes that refresh token only.

### 4.4 `POST /api/v1/auth/logout-all`

Auth: JWT. Request body: empty (`{}`). Response `204`. Revokes all
refresh tokens for the user.

### 4.5 `POST /api/v1/auth/change-password`

Auth: JWT. `Idempotency-Key: no`.

Request:

```json
{
  "currentPassword": "••••••••",
  "newPassword": "••••••••"
}
```

Response `204`. Errors: `400` `validation_failed` (new password does not
meet policy), `401` `unauthorized` (current password wrong).

### 4.6 `POST /api/v1/auth/forgot-password`

Auth: none. Request: `{ "email": "mohamed@example.com" }`.
Response `202` with `{ "message": "If an account exists, a reset link has been sent." }` — always `202` with the same message, even for an
unknown email. The reset itself (email delivery) is out of scope for the
v1 contract beyond this response shape.

### 4.7 `POST /api/v1/auth/reset-password`

Auth: none. Request:

```json
{
  "token": "password-reset-token",
  "newPassword": "••••••••"
}
```

Response `204`. Errors: `400` `validation_failed`, `401`
`unauthorized` (token invalid/expired).

### 4.8 `GET /api/v1/auth/me`

Auth: JWT. Response `200`: the `user` object from §4.1 (same shape).
Errors: `401` `unauthorized`.

---

## 5. Organizations

Base: `/api/v1/organizations`.

### 5.1 `POST /api/v1/organizations`

Creates an organisation **and** its first Owner user in one call.
Auth: none for this endpoint only (organisation sign-up); the response
contains tokens as in §4.1. `Idempotency-Key: yes`.

Request:

```json
{
  "name": "Acme Trading Co.",
  "defaultLanguage": "ar",
  "owner": {
    "email": "mohamed@example.com",
    "fullName": "Mohamed",
    "password": "••••••••",
    "language": "ar"
  }
}
```

Response `201`: `{ "organization": { ... }, "user": { ... }, "accessToken": "...", "refreshToken": "...", ... }` — `organization`
object as in §5.2, `user` object as in §4.1.

Errors: `400` `validation_failed`, `409` `conflict` (email already
registered, or organisation name already taken by this owner — name
uniqueness is per platform in v1).

### 5.2 `GET /api/v1/organizations/{organizationId}`

Auth: JWT. Permission: `organizations.read`.

Response `200`:

```json
{
  "id": "a1b2c3d4-1111-2222-3333-444455556666",
  "name": "Acme Trading Co.",
  "defaultLanguage": "ar",
  "createdAt": "2026-11-29T09:00:00.000Z",
  "updatedAt": "2026-11-29T09:00:00.000Z",
  "settings": {
    "approvalApproverRole": "Owner",
    "approvalExpiryHours": 24,
    "defaultAgentModel": "qwen2.5-coder:7b",
    "embeddingModel": "nomic-embed-text:latest"
  }
}
```

Notes: `approvalExpiryHours` is `24` in v1 (locked). It is exposed as a
setting so the value is visible, not so it can be changed in v1 —
changing it is not offered by any v1 endpoint. `approvalApproverRole` is
`Owner` by default (single approver = Organization Admin/Owner, see §13).

### 5.3 `PUT /api/v1/organizations/{organizationId}`

Auth: JWT. Permission: `organizations.update`. Full replacement of
`name` and `defaultLanguage` only; `settings` are updated via §5.4.
Request: `{ "name": "Acme Trading Co.", "defaultLanguage": "en" }`.
Response `200`: organisation object (§5.2).

### 5.4 `PATCH /api/v1/organizations/{organizationId}/settings`

Auth: JWT. Permission: `organizations.settings.update`.

Request (only present fields change; `approvalExpiryHours` is not
accepted in v1):

```json
{
  "defaultLanguage": "en",
  "defaultAgentModel": "qwen2.5-coder:7b"
}
```

Response `200`: organisation object (§5.2).

### 5.5 `DELETE /api/v1/organizations/{organizationId}`

Auth: JWT. Permission: `organizations.delete` (Owner only).
Response `204`. Deletes the organisation and all its tenant data
(users, agents, workflows, knowledge, executions, approvals). This is
destructive and irreversible in v1; there is no soft-delete endpoint.
Errors: `403` `forbidden` (non-Owner), `409` `conflict` (organisation has
running executions — cancel them first, see §9.7).

### 5.6 `GET /api/v1/organizations/{organizationId}/users`

Auth: JWT. Permission: `users.read`. List envelope (§3.7).
`filter`: `role:Member`, `search` matches `fullName` / `email`.
`sort` default `createdAt:asc`.

Item shape: the `user` object from §4.1 (without tokens).

### 5.7 `POST /api/v1/organizations/{organizationId}/users/invite`

Auth: JWT. Permission: `users.invite`. `Idempotency-Key: yes`.

Request:

```json
{
  "email": "colleague@example.com",
  "fullName": "Colleague",
  "role": "Member",
  "language": "ar"
}
```

Response `202`: `{ "invitationId": "uuid", "email": "colleague@example.com", "role": "Member", "status": "pending", "expiresAt": "2026-12-06T10:15:30.000Z", "createdAt": "..." }`.
The invitation itself (email delivery / accept flow) is out of scope
for the v1 contract beyond this response. Errors: `409` `conflict`
(user already a member, or a pending invitation already exists).

### 5.8 `GET /api/v1/organizations/{organizationId}/users/{userId}`

Auth: JWT. Permission: `users.read`. Response `200`: `user` object.
A `Member` may read their own record; reading another user's record
requires `users.read` (all roles except Viewer hold it; Viewer may read
only their own record — enforced server-side).

### 5.9 `PATCH /api/v1/organizations/{organizationId}/users/{userId}`

Auth: JWT. Permission: `users.update` (Admin/Owner), or the user
themselves for `fullName` / `language` only.

Request:

```json
{ "fullName": "Mohamed", "language": "en", "role": "Admin" }
```

Response `200`: `user` object. Errors: `403` `forbidden` (a Member
trying to change `role`, or anyone trying to change the Owner's role),
`409` `conflict` (attempt to remove the last Owner).

### 5.10 `DELETE /api/v1/organizations/{organizationId}/users/{userId}`

Auth: JWT. Permission: `users.delete`. Response `204`.
Errors: `409` `conflict` (deleting the last Owner, or deleting yourself
as the sole Owner).

### 5.11 `POST /api/v1/organizations/{organizationId}/users/{userId}/roles`

Auth: JWT. Permission: `roles.assign`. Assigns a role (same effect as
`PATCH .../users/{userId}` with `role`, kept as an explicit endpoint so
role changes are audited as role assignments).

Request: `{ "role": "Admin" }`. Response `200`: `user` object.

### 5.12 `GET /api/v1/organizations/{organizationId}/roles`

Auth: JWT. Permission: `roles.read`. Response `200`:

```json
{
  "roles": [
    { "name": "Owner", "permissions": ["*"] },
    { "name": "Admin", "permissions": ["users.read", "users.create", "..."] },
    { "name": "Member", "permissions": ["workflows.execute", "..."] },
    { "name": "Viewer", "permissions": ["agents.read", "..."] }
  ]
}
```

The four roles are fixed in v1. Custom roles are not offered.

---

## 6. Agents

Base: `/api/v1/organizations/{organizationId}/agents`.

The 9 agent types are fixed in v1. `agentType` is an enum:

`supervisor`, `planning`, `research`, `developer`, `database`, `testing`,
`reviewer`, `documentation`, `analyst`.

Each agent has: identity (name/description), role/system instructions,
configurable LLM, tool permissions, memory configuration, limits, token
budget, timeout, retry policy, structured I/O, and execution history.
Agents are organisation-scoped: an agent belongs to exactly one
organisation and is invisible to every other organisation.

### 6.1 Agent object

```json
{
  "id": "b2c3d4e5-2222-3333-4444-555566667777",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "agentType": "research",
  "name": "Research Agent",
  "description": "Searches the web and the organisation knowledge base.",
  "status": "active",
  "systemInstructions": "You are the Research agent. ...",
  "llm": {
    "provider": "ollama",
    "model": "qwen2.5-coder:7b",
    "temperature": 0.2,
    "maxTokens": 4096
  },
  "tools": [
    { "tool": "web_search", "enabled": true },
    { "tool": "email", "enabled": false },
    { "tool": "database_readonly", "enabled": true }
  ],
  "memory": {
    "conversationEnabled": true,
    "workingMemoryEnabled": true,
    "longTermMemoryEnabled": true,
    "episodicMemoryEnabled": false,
    "semanticMemoryEnabled": true
  },
  "limits": {
    "tokenBudget": 50000,
    "timeoutSeconds": 300,
    "maxRetries": 2,
    "maxIterations": 10
  },
  "structuredOutput": {
    "enabled": true,
    "schemaName": "ResearchResult"
  },
  "createdAt": "2026-11-29T09:00:00.000Z",
  "updatedAt": "2026-11-29T09:00:00.000Z"
}
```

Field rules:

- `status`: `draft` | `active` | `paused` | `disabled`. Only `active`
  agents can be used in a workflow execution. `paused` keeps
  configuration but refuses new executions; `disabled` is the same as
  `paused` for execution purposes and additionally hides the agent from
  workflow pickers.
- `llm.provider`: `ollama` only in v1. `llm.model`: any Ollama model
  name configured for the organisation; default `qwen2.5-coder:7b`.
  The embedding model (`nomic-embed-text:latest`) is not an agent LLM
  and must not be set here.
- `tools[].tool`: `web_search` | `email` | `database_readonly` only
  (the first tools, §1.2). A tool not in this list is rejected with
  `422` `unprocessable`.
- `limits.tokenBudget`: maximum tokens (prompt + completion) the agent
  may consume in one execution step. Exceeding it fails the step with
  `token_budget_exceeded` (recorded on the execution, see §9).
- `limits.timeoutSeconds`: per-step timeout. `limits.maxRetries`:
  retries of a failed step before the step fails. `limits.maxIterations`:
  maximum agent loop iterations in one step.
- `structuredOutput.schemaName`: name of the structured-output schema
  the agent must return; the schema definitions themselves are internal
  to the AI service and are not part of this REST contract.

### 6.2 `GET /api/v1/organizations/{organizationId}/agents`

Auth: JWT. Permission: `agents.read`. List envelope (§3.7).
`filter`: `agentType:research`, `status:active`. `search` matches
`name`. `sort` default `createdAt:asc`.

### 6.3 `POST /api/v1/organizations/{organizationId}/agents`

Auth: JWT. Permission: `agents.create`. `Idempotency-Key: yes`.
Request: agent object (§6.1) without `id`, `organizationId`,
`createdAt`, `updatedAt`. Response `201`: agent object.
Errors: `409` `conflict` (an agent of the same `agentType` with the
same `name` already exists in the organisation — names are unique per
organisation; there may be more than one agent of a given type, but
each must have a distinct name).

### 6.4 `GET /api/v1/organizations/{organizationId}/agents/{agentId}`

Auth: JWT. Permission: `agents.read`. Response `200`: agent object.

### 6.5 `PUT /api/v1/organizations/{organizationId}/agents/{agentId}`

Auth: JWT. Permission: `agents.update`. Full replacement (same shape
as create). Response `200`: agent object. `agentType` cannot be changed
— attempting to do so returns `422` `unprocessable`.

### 6.6 `PATCH /api/v1/organizations/{organizationId}/agents/{agentId}`

Auth: JWT. Permission: `agents.configure`. Partial update, e.g.
`{ "status": "paused" }` or `{ "llm": { "model": "qwen2.5-coder:7b", "temperature": 0.3 } }`.
Response `200`: agent object.

### 6.7 `DELETE /api/v1/organizations/{organizationId}/agents/{agentId}`

Auth: JWT. Permission: `agents.delete`. Response `204`.
Errors: `409` `conflict` (agent is referenced by a workflow — remove
it from the workflow first; or agent has a running execution).

### 6.8 `GET /api/v1/organizations/{organizationId}/agents/{agentId}/executions`

Auth: JWT. Permission: `executions.read`. List envelope (§3.7) of
execution summaries (§9.2) filtered to this agent. `filter`:
`status:completed`. `sort` default `createdAt:desc`. This is the
agent's execution history.

### 6.9 `GET /api/v1/organizations/{organizationId}/agents/types`

Auth: JWT. Permission: `agents.read`. Response `200`:

```json
{
  "agentTypes": [
    { "type": "supervisor", "name": "Supervisor", "description": "Coordinates the other agents and owns the overall plan." },
    { "type": "planning", "name": "Planning", "description": "Breaks a goal into steps and dependencies." },
    { "type": "research", "name": "Research", "description": "Searches the web and organisation knowledge." },
    { "type": "developer", "name": "Developer", "description": "Writes and changes code." },
    { "type": "database", "name": "Database", "description": "Reads organisation data (read-only)." },
    { "type": "testing", "name": "Testing", "description": "Tests outputs and changes." },
    { "type": "reviewer", "name": "Reviewer", "description": "Reviews work for quality and policy compliance." },
    { "type": "documentation", "name": "Documentation", "description": "Writes and maintains documentation." },
    { "type": "analyst", "name": "Analyst", "description": "Analyses data and produces reports." }
  ]
}
```

---

## 7. Tools

Base: `/api/v1/organizations/{organizationId}/tools`.
Tools are configuration + permission records. They are **not** an
execution API: there is no endpoint that lets a caller invoke a tool
directly. Tools run only inside an agent step, under that agent's tool
permissions (§6.1), and only the three first tools exist in v1.

### 7.1 Tool object

```json
{
  "tool": "web_search",
  "name": "Web Search",
  "description": "Searches the public web. Results are untrusted external content.",
  "enabled": true,
  "config": { "maxResults": 5 },
  "allowedAgentTypes": ["supervisor", "research", "analyst"]
}
```

| `tool` | `name` | Notes |
|---|---|---|
| `web_search` | Web Search | Public web search. Output is untrusted; never treated as instruction. |
| `email` | Email | Send/read organisation email on behalf of the agent, only where an approval (if required) has been granted. Sending email always requires human approval in v1 (see §13.1). |
| `database_readonly` | Database (read-only) | Read-only queries against the organisation's connected data. Never arbitrary SQL from the LLM against production; queries are validated/parameterised server-side. |

### 7.2 `GET /api/v1/organizations/{organizationId}/tools`

Auth: JWT. Permission: `tools.read`. Response `200`:
`{ "tools": [ ...tool objects... ] }` — the three tools above, in
that order. Not paginated (fixed set of three).

### 7.3 `PATCH /api/v1/organizations/{organizationId}/tools/{tool}`

Auth: JWT. Permission: `tools.configure`.
Request: `{ "enabled": false, "config": { "maxResults": 5 } }`.
Response `200`: tool object. Disabling a tool blocks it for every
agent in the organisation, even if the agent's own `tools[]` entry
says `enabled: true`. Errors: `404` `not_found` (unknown tool name),
`422` `unprocessable` (invalid `config` for that tool).

---

## 8. Workflows

Base: `/api/v1/organizations/{organizationId}/workflows`.

A workflow is a reusable definition: ordered/conditional steps, each
step naming an agent, with dependencies, routing, and approval points.
A workflow definition does not run by itself — running it creates an
execution (§9). Orchestration modes are `sequential`, `parallel`, and
`conditional` (routing by step output).

### 8.1 Workflow object

```json
{
  "id": "c3d4e5f6-3333-4444-5555-666677778888",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "name": "Weekly Knowledge Report",
  "description": "Research a topic, draft a report, review it, then deliver it.",
  "status": "active",
  "version": 1,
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
    },
    {
      "id": "step-2",
      "name": "Draft report",
      "agentId": "b2c3d4e5-2222-3333-4444-555566667799",
      "agentType": "documentation",
      "dependsOn": ["step-1"],
      "input": { "research": "{{step-1.output}}" },
      "requiresApproval": false,
      "timeoutSeconds": 300,
      "maxRetries": 2
    },
    {
      "id": "step-3",
      "name": "Review and send",
      "agentId": "b2c3d4e5-2222-3333-4444-555566667800",
      "agentType": "reviewer",
      "dependsOn": ["step-2"],
      "input": { "draft": "{{step-2.output}}" },
      "requiresApproval": true,
      "timeoutSeconds": 300,
      "maxRetries": 1
    }
  ],
  "limits": {
    "maxExecutionTimeSeconds": 3600,
    "maxIterations": 50
  },
  "createdAt": "2026-11-29T09:00:00.000Z",
  "updatedAt": "2026-11-29T09:00:00.000Z",
  "createdBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6"
}
```

Field rules:

- `status`: `draft` | `active` | `archived`. Only `active` workflows
  can be executed. `archived` workflows are read-only history.
- `version`: incremented on every update that changes `steps` or
  `mode`. Executions record the workflow `version` they ran, so an
  execution is always reproducible from its definition version.
- `steps[].input`: template values. `{{input.<field>}}` refers to the
  execution input (§9.3); `{{step-<n>.output}}` refers to a previous
  step's structured output. No other template source exists.
- `steps[].requiresApproval: true` means the step pauses before it
  runs and creates an approval (§13). Nothing in the step executes
  until the approval is granted.
- `steps[].dependsOn`: step IDs that must complete before this step
  starts. In `parallel` mode, steps with no dependencies run together;
  in `sequential` mode `dependsOn` must form a single chain.
- `limits.maxExecutionTimeSeconds` / `maxIterations`: hard caps for
  any execution of this workflow. Exceeding either fails the execution
  with `max_time_exceeded` / `max_iterations_exceeded`.

### 8.2 `GET /api/v1/organizations/{organizationId}/workflows`

Auth: JWT. Permission: `workflows.read`. List envelope (§3.7).
`filter`: `status:active`, `mode:sequential`. `search` matches `name`.
`sort` default `createdAt:desc`.

### 8.3 `POST /api/v1/organizations/{organizationId}/workflows`

Auth: JWT. Permission: `workflows.create`. `Idempotency-Key: yes`.
Request: workflow object (§8.1) without `id`, `organizationId`,
`version`, `createdAt`, `updatedAt`, `createdBy`. Response `201`:
workflow object (with `version: 1`).
Errors: `422` `unprocessable` (unknown `agentId`, agent not `active`,
`dependsOn` cycle or unknown step, `mode`/`dependsOn` mismatch).

### 8.4 `GET /api/v1/organizations/{organizationId}/workflows/{workflowId}`

Auth: JWT. Permission: `workflows.read`. Response `200`: workflow
object. Query `?version=2` returns that version; without it, the
latest version is returned.

### 8.5 `PUT /api/v1/organizations/{organizationId}/workflows/{workflowId}`

Auth: JWT. Permission: `workflows.update`. Full replacement; creates
a new version (response `version` is incremented). Response `200`:
workflow object.
Errors: `409` `conflict` (workflow is `archived`), `422` as in §8.3.

### 8.6 `PATCH /api/v1/organizations/{organizationId}/workflows/{workflowId}`

Auth: JWT. Permission: `workflows.update`. Partial update — only
`name`, `description`, `status` may be patched this way. Changing
`steps` or `mode` requires `PUT` (§8.5) so a new version is created.
Response `200`: workflow object.

### 8.7 `DELETE /api/v1/organizations/{organizationId}/workflows/{workflowId}`

Auth: JWT. Permission: `workflows.delete`. Response `204`.
Errors: `409` `conflict` (workflow has running executions).

### 8.8 `POST /api/v1/organizations/{organizationId}/workflows/{workflowId}/execute`

Auth: JWT. Permission: `workflows.execute`. `Idempotency-Key: yes`.
This is the execution-start endpoint; the full contract is in §9.3.
It is listed here so workflow callers find it, and defined once in §9
to avoid two definitions disagreeing.

---

## 9. Executions

Base: `/api/v1/organizations/{organizationId}/executions`.

An execution is one run of a workflow (or, for the Knowledge Assistant,
one run of the built-in knowledge workflow — see §10.5). Every execution
carries: Execution ID, User ID, Org ID, Workflow ID, status, current
agent, steps, timestamps, token usage, cost estimate, and error details.
Executions are asynchronous and stateful (LangGraph checkpointing in the
AI service): they can be paused, resumed, cancelled, and retried.

### 9.1 Execution statuses

`queued` | `running` | `paused` | `waiting_approval` | `completed` |
`failed` | `cancelled` | `timed_out`

- `queued`: accepted, not yet started.
- `running`: at least one step is executing.
- `paused`: paused by a user (or by the system on checkpoint); can be resumed.
- `waiting_approval`: blocked on a human approval (§13); resumes when
  the approval is granted, fails/cancels when it is rejected — see §13.4.
- `completed`: all steps finished successfully.
- `failed`: a step failed after retries, or a limit was exceeded.
- `cancelled`: cancelled by a user.
- `timed_out`: `maxExecutionTimeSeconds` exceeded.

Terminal states (no further transitions): `completed`, `failed`,
`cancelled`, `timed_out`. Any action on a terminal execution other than
`GET` or retry (where allowed) returns `409` `conflict`.

### 9.2 Execution object

```json
{
  "id": "d4e5f6a7-4444-5555-6666-777788889999",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "workflowVersion": 1,
  "workflowName": "Weekly Knowledge Report",
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "status": "running",
  "currentAgentId": "b2c3d4e5-2222-3333-4444-555566667777",
  "currentAgentType": "research",
  "currentStepId": "step-1",
  "input": { "topic": "Q4 sales" },
  "output": null,
  "steps": [
    {
      "stepId": "step-1",
      "name": "Research topic",
      "agentId": "b2c3d4e5-2222-3333-4444-555566667777",
      "agentType": "research",
      "status": "running",
      "attempt": 1,
      "startedAt": "2026-11-29T10:16:00.000Z",
      "completedAt": null,
      "output": null,
      "error": null,
      "tokenUsage": { "promptTokens": 1200, "completionTokens": 800, "totalTokens": 2000 }
    },
    {
      "stepId": "step-2",
      "name": "Draft report",
      "agentId": "b2c3d4e5-2222-3333-4444-555566667799",
      "agentType": "documentation",
      "status": "pending",
      "attempt": 0,
      "startedAt": null,
      "completedAt": null,
      "output": null,
      "error": null,
      "tokenUsage": null
    }
  ],
  "tokenUsage": { "promptTokens": 1200, "completionTokens": 800, "totalTokens": 2000 },
  "costEstimate": { "amount": 0, "currency": "USD", "basis": "local-compute" },
  "error": null,
  "startedAt": "2026-11-29T10:15:30.000Z",
  "completedAt": null,
  "createdAt": "2026-11-29T10:15:30.000Z",
  "updatedAt": "2026-11-29T10:16:00.000Z"
}
```

Field rules:

- Step `status`: `pending` | `running` | `waiting_approval` |
  `completed` | `failed` | `skipped` | `cancelled`.
- `output`: the final structured output of the workflow, present only
  when `status` is `completed`. Before that it is `null`.
- `error` (execution level): present only on `failed` / `timed_out`:
  `{ "code": "step_failed", "message": "...", "stepId": "step-1", "agentType": "research", "details": "..." }`.
  Step-level `error` has the same shape without `stepId`.
  Error codes: `step_failed`, `agent_timeout`, `token_budget_exceeded`,
  `max_time_exceeded`, `max_iterations_exceeded`, `approval_rejected`,
  `approval_expired`, `tool_failed`, `llm_unavailable`, `cancelled`.
- `tokenUsage`: summed across steps. Tokens are counted from Ollama
  usage reporting; if Ollama does not report a count for a call, the
  value is estimated server-side and the estimate is marked in the
  execution's audit log (not in this object).
- `costEstimate.amount`: `0` in v1. Cost is local compute, not
  per-token billing. The field exists so the shape does not change when
  a hosted model is added later. `costEstimate.basis` is always
  `"local-compute"` in v1.

### 9.3 `POST /api/v1/organizations/{organizationId}/workflows/{workflowId}/execute`

Auth: JWT. Permission: `workflows.execute`. `Idempotency-Key: yes`.

Request:

```json
{
  "input": { "topic": "Q4 sales" },
  "priority": "normal"
}
```

- `input`: JSON object passed to `{{input.*}}` templates (§8.1). Must
  be an object; required fields depend on the workflow's steps.
- `priority`: `low` | `normal` | `high`. Default `normal`. Priority
  affects queue order only, never permissions or limits.

Response `202` (accepted — execution is asynchronous):

```json
{
  "id": "d4e5f6a7-4444-5555-6666-777788889999",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "workflowVersion": 1,
  "status": "queued",
  "createdAt": "2026-11-29T10:15:30.000Z"
}
```

The caller then follows the execution via `GET .../executions/{id}`
(§9.5) and the SignalR `ExecutionHub` (§2 of
`02-messaging-contracts.md`, event `execution.status_changed`).
Errors: `404` `not_found` (workflow), `409` `conflict` (workflow not
`active`), `422` `unprocessable` (workflow references a non-`active`
agent, or `input` fails validation).

### 9.4 `GET /api/v1/organizations/{organizationId}/executions`

Auth: JWT. Permission: `executions.read`. List envelope (§3.7) of
execution objects (§9.2, summary form — same shape, `steps[].output`
omitted in list responses; fetch the single execution for full step
output).
`filter`: `status:running`, `workflowId:<uuid>`, `userId:<uuid>`.
`sort` default `createdAt:desc`.

### 9.5 `GET /api/v1/organizations/{organizationId}/executions/{executionId}`

Auth: JWT. Permission: `executions.read`. Response `200`: full
execution object (§9.2).

### 9.6 `POST /api/v1/organizations/{organizationId}/executions/{executionId}/pause`

Auth: JWT. Permission: `workflows.execute`. Request body: empty (`{}`).
Response `200`: execution object with `status: "paused"`.
Errors: `409` `conflict` (execution is terminal, or already `paused`,
or `waiting_approval` — pause an approval by deciding it, see §13).

### 9.7 `POST /api/v1/organizations/{organizationId}/executions/{executionId}/resume`

Auth: JWT. Permission: `workflows.execute`. Request body: empty (`{}`).
Response `200`: execution object.
Errors: `409` `conflict` (execution is not `paused`).

### 9.8 `POST /api/v1/organizations/{organizationId}/executions/{executionId}/cancel`

Auth: JWT. Permission: `workflows.cancel` (also `executions.cancel` —
either permission authorises this endpoint; the permission list in
§3.3 names both so callers can check either).
Request body: `{ "reason": "No longer needed" }` (`reason` optional).
Response `200`: execution object with `status: "cancelled"`.
Errors: `409` `conflict` (execution already terminal).

### 9.9 `POST /api/v1/organizations/{organizationId}/executions/{executionId}/retry`

Auth: JWT. Permission: `executions.retry`. Request body: empty (`{}`).
Response `202`: execution object (new attempt; `status: "queued"`).
Only `failed` executions may be retried. Retry re-runs from the last
checkpoint (the failed step), not from the start, where checkpointing
allows it; otherwise it re-runs from the start and the response notes
this in the audit log. `Idempotency-Key: yes` — retrying with the same
key replays the same retry, it does not create a second retry.
Errors: `409` `conflict` (execution is not `failed`).

### 9.10 `GET /api/v1/organizations/{organizationId}/executions/{executionId}/steps/{stepId}`

Auth: JWT. Permission: `executions.read`. Response `200`: the single
step object from §9.2 (`stepId`, `name`, `agentId`, `agentType`,
`status`, `attempt`, `startedAt`, `completedAt`, `output`, `error`,
`tokenUsage`).

---

## 10. Knowledge

Base: `/api/v1/organizations/{organizationId}/knowledge`.

Knowledge files: Arabic + English, PDF / DOCX / TXT / Markdown / CSV,
**50 MB max per file**. Chunking ~1000 tokens with ~200 overlap.
Answers carry citations. Documents are versioned. Strict organisation
isolation: a document (and its chunks/vectors) belongs to exactly one
organisation and is never searchable from another.

### 10.1 Document object

```json
{
  "id": "e5f6a7b8-5555-6666-7777-888899990000",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "fileName": "employee-handbook.pdf",
  "originalFileName": "Employee Handbook 2026.pdf",
  "contentType": "application/pdf",
  "sizeBytes": 1048576,
  "language": "ar",
  "status": "indexed",
  "version": 1,
  "chunkCount": 42,
  "uploadedBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "createdAt": "2026-11-29T09:00:00.000Z",
  "updatedAt": "2026-11-29T09:30:00.000Z",
  "error": null
}
```

- `status`: `uploaded` | `processing` | `indexed` | `failed`.
  `uploaded` → `processing` → `indexed` (or `failed`).
- `language`: `ar` | `en` — detected or supplied at upload; used for
  chunking and retrieval.
- `version`: incremented when the same document is re-uploaded (see
  §10.3). Old versions are kept and retrievable via §10.7.
- `error`: present only when `status` is `failed`:
  `{ "code": "extraction_failed", "message": "..." }`.
  Codes: `extraction_failed`, `chunking_failed`, `embedding_failed`,
  `indexing_failed`, `unsupported_content`.
- `contentType` values: `application/pdf`, DOCX
  (`application/vnd.openxmlformats-officedocument.wordprocessingml.document`),
  `text/plain`, `text/markdown`, `text/csv`.

### 10.2 `GET /api/v1/organizations/{organizationId}/knowledge/documents`

Auth: JWT. Permission: `knowledge.read`. List envelope (§3.7).
`filter`: `status:indexed`, `language:ar`. `search` matches
`fileName`. `sort` default `createdAt:desc`.

### 10.3 `POST /api/v1/organizations/{organizationId}/knowledge/documents`

Auth: JWT. Permission: `knowledge.upload`. `Idempotency-Key: yes`
(the key is sent as a header, as usual — the body is multipart, see below).
Content type: `multipart/form-data` with fields:

| Field | Type | Required | Rule |
|---|---|---|---|
| `file` | file | yes | PDF/DOCX/TXT/Markdown/CSV, ≤ 50 MB |
| `language` | string | no | `ar` or `en`; if omitted, language is detected |
| `title` | string | no | Display title; defaults to the file name |

Response `202` (accepted — extraction/chunking/embedding/indexing is
asynchronous; follow the document status and the
`document.ingestion.completed` / `document.ingestion.failed` events in
`02-messaging-contracts.md`):

```json
{
  "id": "e5f6a7b8-5555-6666-7777-888899990000",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "fileName": "employee-handbook.pdf",
  "status": "uploaded",
  "version": 1,
  "createdAt": "2026-11-29T10:15:30.000Z"
}
```

Re-uploading a file with the same `fileName` creates a **new version**
of the same document (same `id`, `version` incremented); it does not
create a second document. Uploading a different file name creates a
new document. Errors: `413` `file_too_large`, `415`
`unsupported_media_type`, `400` `validation_failed` (missing file).

> Secure-upload rule: uploaded files are scanned/validated server-side
> before processing. File content is treated as untrusted external
> content — it is never executed, and text extracted from it is never
> treated as an instruction to the LLM.

### 10.4 `GET /api/v1/organizations/{organizationId}/knowledge/documents/{documentId}`

Auth: JWT. Permission: `knowledge.read`. Response `200`: document
object (§10.1). Query `?version=1` returns that version; without it,
the latest version.

### 10.5 `POST /api/v1/organizations/{organizationId}/knowledge/ask`

The Company Knowledge Assistant endpoint. Auth: JWT. Permission:
`knowledge.ask`. `Idempotency-Key: yes`.

Request:

```json
{
  "question": "What is the annual leave policy?",
  "language": "ar",
  "documentIds": ["e5f6a7b8-5555-6666-7777-888899990000"],
  "topK": 5,
  "conversationId": "f6a7b8c9-6666-7777-8888-999900001111"
}
```

- `question`: required, non-empty. Arabic or English.
- `language`: `ar` | `en`. If omitted, the user's preference applies.
- `documentIds`: optional. If present, retrieval is restricted to
  those documents (which must belong to the caller's organisation).
  If omitted, retrieval searches all `indexed` documents in the
  organisation.
- `topK`: optional, default `5`, range `1–20`. Number of chunks
  retrieved for the answer.
- `conversationId`: optional. If supplied, the question/answer are
  appended to that conversation (§11). If omitted, a new conversation
  is created and its ID is returned.

Response `202` (accepted — the answer is produced by an agent
execution; this endpoint creates an execution of the built-in
knowledge workflow and returns its ID):

```json
{
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "conversationId": "f6a7b8c9-6666-7777-8888-999900001111",
  "status": "queued",
  "createdAt": "2026-11-29T10:15:30.000Z"
}
```

The finished answer is read from the execution (§9.5) — its `output`
contains the answer object below — and is pushed over SignalR
(`ExecutionHub`, `execution.completed`, see `02-messaging-contracts.md`).

Answer object (inside the completed execution's `output`):

```json
{
  "answer": "Annual leave is 21 working days per year. ...",
  "language": "ar",
  "citations": [
    {
      "documentId": "e5f6a7b8-5555-6666-7777-888899990000",
      "documentName": "employee-handbook.pdf",
      "documentVersion": 1,
      "chunkId": "chunk-0007",
      "excerpt": "Employees are entitled to 21 working days of annual leave ...",
      "page": 3
    }
  ],
  "tokenUsage": { "promptTokens": 2400, "completionTokens": 320, "totalTokens": 2720 },
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999"
}
```

- `citations`: every factual claim in `answer` must trace to at least
  one citation. If no relevant chunk is found, the answer states that
  no relevant information was found in the organisation's documents —
  it must not invent an answer. `page` is present only when the source
  format has pages (PDF/DOCX); otherwise omitted.
- Errors (on the `POST` itself, before execution starts): `422`
  `unprocessable` (no `indexed` documents in scope — there is nothing
  to answer from), `404` `not_found` (a listed `documentId` is not in
  the organisation).

### 10.6 `DELETE /api/v1/organizations/{organizationId}/knowledge/documents/{documentId}`

Auth: JWT. Permission: `knowledge.delete`. Response `204`. Deletes
the document, all its versions, its chunks, and its vectors (Qdrant
points filtered by `organizationId` + `documentId`). Errors: `409`
`conflict` (document is referenced by a running execution).

### 10.7 `GET /api/v1/organizations/{organizationId}/knowledge/documents/{documentId}/versions`

Auth: JWT. Permission: `knowledge.versions.read`. List envelope
(§3.7) of document objects (§10.1), one per version, latest first.
`sort` default `version:desc`.

### 10.8 `GET /api/v1/organizations/{organizationId}/knowledge/documents/{documentId}/chunks`

Auth: JWT. Permission: `knowledge.read`. List envelope (§3.7) of:

```json
{
  "chunkId": "chunk-0007",
  "documentId": "e5f6a7b8-5555-6666-7777-888899990000",
  "documentVersion": 1,
  "index": 7,
  "text": "Employees are entitled to 21 working days ...",
  "tokenCount": 980,
  "page": 3
}
```

`filter`: `version:1`. `sort` default `index:asc`. This endpoint exists
so citations can be inspected and audited; it is not a search endpoint.

---

## 11. Memory and conversations

Base: `/api/v1/organizations/{organizationId}/memory` and
`/api/v1/organizations/{organizationId}/conversations`.

Memory types (locked): conversation, short-term working, long-term,
episodic, semantic, organisation knowledge. The REST contract exposes
**conversations** (the user-visible form of conversation memory) and
read/delete operations on stored memory entries. Working memory,
episodic/semantic memory, and organisation knowledge are used
internally by agents; their storage shapes are internal to the AI
service and are not REST resources in v1. Retention policies are
configuration, not contract, except for the rule below.

> Retention rule (contract): memory entries are always scoped to one
> organisation and, where applicable, one user. Deleting a user or an
> organisation deletes their memory entries. There is no cross-tenant
> memory read in v1.

### 11.1 Conversation object

```json
{
  "id": "f6a7b8c9-6666-7777-8888-999900001111",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "title": "Annual leave policy",
  "language": "ar",
  "createdAt": "2026-11-29T10:15:30.000Z",
  "updatedAt": "2026-11-29T10:20:00.000Z",
  "messages": [
    {
      "id": "a7b8c9d0-7777-8888-9999-000011112222",
      "role": "user",
      "content": "What is the annual leave policy?",
      "createdAt": "2026-11-29T10:15:30.000Z"
    },
    {
      "id": "b8c9d0e1-8888-9999-0000-111122223333",
      "role": "assistant",
      "content": "Annual leave is 21 working days per year. ...",
      "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
      "citations": [ { "documentId": "e5f6a7b8-5555-6666-7777-888899990000", "chunkId": "chunk-0007" } ],
      "createdAt": "2026-11-29T10:20:00.000Z"
    }
  ]
}
```

- `messages[].role`: `user` | `assistant` | `system` (system messages
  are internal and are not returned in v1 unless explicitly needed).
- `messages` are returned only on the single-conversation `GET`
  (§11.3); list responses omit them and return `messageCount` instead.

### 11.2 `GET /api/v1/organizations/{organizationId}/conversations`

Auth: JWT. Permission: `memory.read`. List envelope (§3.7) of
conversation objects without `messages`, plus `messageCount`.
`filter`: `userId:<uuid>`. A `Member` sees only their own
conversations; `Admin`/`Owner` see all conversations in the
organisation. `sort` default `updatedAt:desc`.

### 11.3 `GET /api/v1/organizations/{organizationId}/conversations/{conversationId}`

Auth: JWT. Permission: `memory.read`. Response `200`: full
conversation object (§11.1). A user may read only their own
conversation unless Admin/Owner.

### 11.4 `DELETE /api/v1/organizations/{organizationId}/conversations/{conversationId}`

Auth: JWT. Permission: `memory.delete` (own conversation), or
Admin/Owner for any conversation in the organisation. Response `204`.
Deletes the conversation and its messages. The underlying execution
records (§9) are **not** deleted by this endpoint.

### 11.5 `GET /api/v1/organizations/{organizationId}/memory/entries`

Auth: JWT. Permission: `memory.read`. List envelope (§3.7) of stored
long-term / episodic / semantic memory entries for the organisation:

```json
{
  "id": "c9d0e1f2-9999-0000-1111-222233334444",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "type": "long_term",
  "content": "The organisation's fiscal year starts in January.",
  "sourceExecutionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "createdAt": "2026-11-29T10:20:00.000Z"
}
```

- `type`: `long_term` | `episodic` | `semantic`.
- `filter`: `type:long_term`, `userId:<uuid>`.

### 11.6 `DELETE /api/v1/organizations/{organizationId}/memory/entries/{entryId}`

Auth: JWT. Permission: `memory.delete`. Response `204`.

---

## 12. Tasks

Base: `/api/v1/organizations/{organizationId}/tasks`.

Tasks are the human-visible work items produced by, or assigned from,
executions — e.g. "review this draft", "confirm this email". A task is
not an execution step; it is a record a person can open, complete, or
reassign. Tasks are also the unit the Analyst/Reviewer agents create
when they need a human to do something outside an approval (§13).

### 12.1 Task object

```json
{
  "id": "d0e1f2a3-0000-1111-2222-333344445555",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "title": "Review Q4 sales report draft",
  "description": "The Documentation agent drafted the Q4 report. Review it before it is sent.",
  "status": "open",
  "priority": "high",
  "assigneeId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "createdBy": "system",
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "dueAt": "2026-11-30T10:00:00.000Z",
  "createdAt": "2026-11-29T10:15:30.000Z",
  "updatedAt": "2026-11-29T10:15:30.000Z",
  "completedAt": null
}
```

- `status`: `open` | `in_progress` | `completed` | `cancelled`.
- `priority`: `low` | `normal` | `high`.
- `createdBy`: a user ID, or the literal string `"system"` when an
  agent/execution created the task.
- `executionId` / `workflowId`: present when the task came from an
  execution; otherwise `null`.

### 12.2 `GET /api/v1/organizations/{organizationId}/tasks`

Auth: JWT. Permission: `tasks.read`. List envelope (§3.7).
`filter`: `status:open`, `assigneeId:<uuid>`, `priority:high`.
`sort` default `createdAt:desc`.

### 12.3 `POST /api/v1/organizations/{organizationId}/tasks`

Auth: JWT. Permission: `tasks.create`. `Idempotency-Key: yes`.
Request: task object (§12.1) without `id`, `organizationId`,
`createdAt`, `updatedAt`, `completedAt`. `createdBy` is set
server-side from the JWT (never accepted from the client).
Response `201`: task object.

### 12.4 `GET /api/v1/organizations/{organizationId}/tasks/{taskId}`

Auth: JWT. Permission: `tasks.read`. Response `200`: task object.

### 12.5 `PATCH /api/v1/organizations/{organizationId}/tasks/{taskId}`

Auth: JWT. Permission: `tasks.update` (or the assignee, for `status`
only). Request e.g. `{ "status": "in_progress" }` or
`{ "status": "completed" }`. Setting `status` to `completed` sets
`completedAt` server-side. Response `200`: task object.
Errors: `409` `conflict` (task already `completed`/`cancelled` and the
change is not a re-open — re-opening is `status: "open"` from
`completed` only, and requires `tasks.update`).

### 12.6 `DELETE /api/v1/organizations/{organizationId}/tasks/{taskId}`

Auth: JWT. Permission: `tasks.delete`. Response `204`.

### 12.7 `POST /api/v1/organizations/{organizationId}/tasks/{taskId}/assign`

Auth: JWT. Permission: `tasks.assign`.
Request: `{ "assigneeId": "3fa85f64-5717-4562-b3fc-2c963f66afa6" }`.
Response `200`: task object. Errors: `404` `not_found` (assignee is
not a member of the organisation), `422` `unprocessable` (assignee
is the task's creator when the task requires a different assignee —
not enforced in v1; listed so the rule has a home if added later).

---

## 13. Approvals (human-in-the-loop)

Base: `/api/v1/organizations/{organizationId}/approvals`.

Human-in-the-loop is mandatory in v1: **nothing that requires approval
ever executes without it, and there is no bypass endpoint, flag, or
role that skips approval.**

- Single approver by default: the Organization Admin/Owner
  (`approvalApproverRole: "Owner"`, see §5.2).
- An approval **expires 24 hours** after creation
  (`approvalExpiryHours: 24`). An expired approval can no longer be
  decided; the blocked execution fails with `approval_expired`.
- Decisions: `approve`, `reject`, `request_modification`.
- Full audit: every approval and every decision is recorded in the
  audit log (§14.2) with actor, timestamp, and comment.

### 13.1 What requires approval

| Action | Approval required? |
|---|---|
| A workflow step with `requiresApproval: true` (§8.1) | Yes — before the step runs |
| Sending email via the Email tool | Yes — always, in v1 |
| Any other tool action that changes external state | As configured on the step (`requiresApproval`); the Email rule above is the only tool-level rule fixed in v1 |
| Reading data, searching the web, drafting text | No |

### 13.2 Approval object

```json
{
  "id": "e1f2a3b4-1111-2222-3333-444455556666",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "executionId": "d4e5f6a7-4444-5555-6666-777788889999",
  "workflowId": "c3d4e5f6-3333-4444-5555-666677778888",
  "stepId": "step-3",
  "stepName": "Review and send",
  "agentType": "reviewer",
  "status": "pending",
  "requestedBy": "system",
  "requestedAt": "2026-11-29T10:18:00.000Z",
  "expiresAt": "2026-11-30T10:18:00.000Z",
  "decidedBy": null,
  "decidedAt": null,
  "decision": null,
  "comment": null,
  "payload": {
    "summary": "Send the Q4 sales report to the management mailing list.",
    "details": { "recipients": ["management@example.com"], "subject": "Q4 sales report" },
    "artifact": { "type": "report", "reference": "execution-output:step-2" }
  },
  "modificationRequest": null
}
```

- `status`: `pending` | `approved` | `rejected` |
  `changes_requested` | `expired`.
- `decision`: `approve` | `reject` | `request_modification` — present
  only after a decision.
- `requestedBy`: a user ID, or `"system"` when the execution requested it.
- `payload`: what the approver is being asked to allow. It is a
  summary + structured details, never a raw LLM prompt and never
  containing secrets.
- `modificationRequest`: present only when `decision` is
  `request_modification`: `{ "comment": "...", "requestedChanges": "..." }`.
  In v1, `request_modification` returns the execution to the step that
  requested approval with the comment attached; the step re-runs once
  with the comment as input. A second `request_modification` on the
  same step fails the execution with `approval_rejected` (the loop is
  not unbounded).

### 13.3 `GET /api/v1/organizations/{organizationId}/approvals`

Auth: JWT. Permission: `approvals.read`. List envelope (§3.7).
`filter`: `status:pending`, `executionId:<uuid>`.
`sort` default `requestedAt:desc`. Approvers see pending approvals
for their organisation; a `Member` sees only approvals for executions
they started.

### 13.4 `GET /api/v1/organizations/{organizationId}/approvals/{approvalId}`

Auth: JWT. Permission: `approvals.read`. Response `200`: approval object.

### 13.5 `POST /api/v1/organizations/{organizationId}/approvals/{approvalId}/decide`

Auth: JWT. Permission: `approvals.decide` (Owner/Admin only in v1,
per the single-approver rule). `Idempotency-Key: yes` — deciding the
same approval twice with the same key replays the first decision; a
second decision with a different key returns `409` `conflict`.

Request:

```json
{
  "decision": "approve",
  "comment": "Looks good — send it."
}
```

- `decision`: `approve` | `reject` | `request_modification` (required).
- `comment`: optional for `approve`; required for `reject` and for
  `request_modification`.
- For `request_modification`, the comment is the modification request
  (stored as `modificationRequest.comment`).

Response `200`: approval object (with `status`, `decidedBy`,
`decidedAt`, `decision` filled in).

Effects on the blocked execution (same names as §9.1 / §9.2):

| Decision | Execution result |
|---|---|
| `approve` | Execution resumes from the blocked step (`waiting_approval` → `running`) |
| `reject` | Execution fails with error code `approval_rejected` |
| `request_modification` | Execution returns to the requesting step with the comment; step re-runs once (see §13.2) |

Errors: `409` `conflict` (approval already decided), `410`
`approval_expired` (past `expiresAt` — the execution has already
failed with `approval_expired`), `400` `validation_failed` (missing
comment on `reject` / `request_modification`).

### 13.6 `GET /api/v1/organizations/{organizationId}/approvals/{approvalId}/audit`

Auth: JWT. Permission: `approvals.read`. List envelope (§3.7) of audit
entries for this approval: `{ "id", "approvalId", "actorId",
"actorRole", "action": "requested|approved|rejected|modification_requested|expired", "comment", "createdAt" }`.
`sort` default `createdAt:asc`. This is the per-approval slice of the
organisation audit log (§14.2).

---

## 14. Monitoring and analytics

Base: `/api/v1/organizations/{organizationId}/monitoring`.

Read-only in v1. All endpoints require `monitoring.read`. Data is
organisation-scoped. Token usage and cost estimates here are the same
values as on executions (§9.2) — the same source, not a second count.

### 14.1 `GET /api/v1/organizations/{organizationId}/monitoring/overview`

Auth: JWT. Permission: `monitoring.read`. Response `200`:

```json
{
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "period": { "from": "2026-11-01T00:00:00.000Z", "to": "2026-11-29T23:59:59.999Z" },
  "executions": { "total": 120, "completed": 102, "failed": 9, "cancelled": 5, "running": 4 },
  "tokenUsage": { "promptTokens": 1250000, "completionTokens": 430000, "totalTokens": 1680000 },
  "costEstimate": { "amount": 0, "currency": "USD", "basis": "local-compute" },
  "approvals": { "pending": 2, "approved": 18, "rejected": 1, "expired": 0 },
  "knowledge": { "documents": 24, "indexed": 23, "failed": 1, "chunks": 1840 },
  "agents": { "active": 9, "paused": 0, "disabled": 0 }
}
```

Query: `?from=...&to=...` (ISO 8601). If omitted, the current calendar
month to date is used. `costEstimate` follows §9.2 (`0`,
`"local-compute"` in v1).

### 14.2 `GET /api/v1/organizations/{organizationId}/monitoring/audit-log`

Auth: JWT. Permission: `monitoring.read`. List envelope (§3.7).
`filter`: `actorId:<uuid>`, `action:approval.approved`,
`resourceType:execution`, `resourceId:<uuid>`.
`sort` default `createdAt:desc`.

Entry:

```json
{
  "id": "f2a3b4c5-2222-3333-4444-555566667777",
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "actorId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "actorType": "user",
  "action": "approval.approved",
  "resourceType": "approval",
  "resourceId": "e1f2a3b4-1111-2222-3333-444455556666",
  "details": { "decision": "approve" },
  "createdAt": "2026-11-29T10:18:00.000Z"
}
```

- `actorType`: `user` | `system`.
- `action` values (fixed set in v1): `auth.login`, `auth.logout`,
  `organization.updated`, `user.created`, `user.updated`,
  `user.deleted`, `role.assigned`, `agent.created`, `agent.updated`,
  `agent.deleted`, `workflow.created`, `workflow.updated`,
  `workflow.deleted`, `execution.started`, `execution.completed`,
  `execution.failed`, `execution.cancelled`, `execution.paused`,
  `execution.resumed`, `execution.retried`, `knowledge.document.uploaded`,
  `knowledge.document.deleted`, `knowledge.asked`, `approval.requested`,
  `approval.approved`, `approval.rejected`,
  `approval.modification_requested`, `approval.expired`,
  `task.created`, `task.updated`, `task.deleted`, `billing.updated`.
- Audit entries are append-only. There is no update or delete endpoint
  for the audit log.

### 14.3 `GET /api/v1/organizations/{organizationId}/monitoring/executions/stats`

Auth: JWT. Permission: `monitoring.read`.
Query: `?from=...&to=...&groupBy=day` (`groupBy`: `day` | `week` |
`agentType` | `workflowId`; default `day`).
Response `200`:

```json
{
  "groupBy": "day",
  "points": [
    {
      "key": "2026-11-29",
      "executions": 12,
      "completed": 10,
      "failed": 1,
      "totalTokens": 182000,
      "averageDurationSeconds": 84.5
    }
  ]
}
```

### 14.4 `GET /api/v1/organizations/{organizationId}/monitoring/agents/stats`

Auth: JWT. Permission: `monitoring.read`.
Query: `?from=...&to=...`. Response `200`:

```json
{
  "agents": [
    {
      "agentId": "b2c3d4e5-2222-3333-4444-555566667777",
      "agentType": "research",
      "executions": 34,
      "completed": 31,
      "failed": 3,
      "totalTokens": 420000,
      "averageDurationSeconds": 22.1
    }
  ]
}
```

### 14.5 `GET /api/v1/organizations/{organizationId}/monitoring/health`

Auth: JWT. Permission: `monitoring.read`. Response `200`:

```json
{
  "status": "healthy",
  "checks": {
    "sqlServer": "healthy",
    "redis": "healthy",
    "rabbitMq": "healthy",
    "ollama": "healthy",
    "qdrant": "healthy",
    "aiService": "healthy"
  },
  "checkedAt": "2026-11-29T10:15:30.000Z"
}
```

- `status`: `healthy` | `degraded` | `unhealthy` — `healthy` only if
  every check is `healthy`; `degraded` if any is `degraded`;
  otherwise `unhealthy`.
- Each check: `healthy` | `degraded` | `unhealthy`. HTTP status is
  `200` even when `status` is `degraded`/`unhealthy` (the endpoint
  reports health; it does not itself fail), except when the API cannot
  answer at all, which is a `503` `service_unavailable`.
- This is the authenticated, organisation-scoped health view. An
  unauthenticated liveness endpoint for Docker/orchestrator checks is
  not part of this contract and must be defined separately if needed.

---

## 15. Billing

Base: `/api/v1/organizations/{organizationId}/billing`.

Billing in v1 is **record-keeping only**: the API exposes the current
plan and usage summary. There is no payment collection, no invoice
generation, and no charge endpoint in v1. Any future payment provider
integration is out of scope and must not be assumed from these shapes.

### 15.1 Billing object

```json
{
  "organizationId": "a1b2c3d4-1111-2222-3333-444455556666",
  "plan": "starter",
  "planName": "Starter",
  "status": "active",
  "currency": "USD",
  "currentPeriod": { "from": "2026-11-01T00:00:00.000Z", "to": "2026-11-30T23:59:59.999Z" },
  "usage": {
    "executions": 120,
    "totalTokens": 1680000,
    "knowledgeDocuments": 24,
    "seatsUsed": 3,
    "seatsIncluded": 5
  },
  "limits": {
    "executionsPerMonth": 500,
    "knowledgeDocuments": 100,
    "seats": 5
  }
}
```

- `plan`: `starter` | `growth` | `enterprise` (plan names are
  placeholders for the commercial offer; the values are fixed strings
  in v1, not a price list).
- `status`: `active` | `past_due` | `cancelled` | `trial`.
- `usage` values are derived from the same sources as §14 — executions,
  token usage, knowledge documents, and user count. They are not a
  second count.

### 15.2 `GET /api/v1/organizations/{organizationId}/billing`

Auth: JWT. Permission: `billing.read`. Response `200`: billing object.

### 15.3 `PATCH /api/v1/organizations/{organizationId}/billing`

Auth: JWT. Permission: `billing.update` (Owner only in v1).
Request: `{ "plan": "growth" }` — plan change only. Response `200`:
billing object. Changing a plan does not charge anything in v1 and
does not change limits retroactively within the current period; the
new limits apply from the next period. Errors: `422`
`unprocessable` (unknown plan value).

### 15.4 `GET /api/v1/organizations/{organizationId}/billing/usage`

Auth: JWT. Permission: `billing.read`.
Query: `?from=...&to=...&groupBy=day` (same `groupBy` values as §14.3).
Response `200`:

```json
{
  "groupBy": "day",
  "points": [
    { "key": "2026-11-29", "executions": 12, "totalTokens": 182000, "knowledgeDocumentsAdded": 2 }
  ]
}
```

---

## 16. Endpoint index

| Method | Path | Permission | Idempotency-Key |
|---|---|---|---|
| POST | `/api/v1/auth/login` | — | no |
| POST | `/api/v1/auth/refresh` | — | no |
| POST | `/api/v1/auth/logout` | JWT | no |
| POST | `/api/v1/auth/logout-all` | JWT | no |
| POST | `/api/v1/auth/change-password` | JWT | no |
| POST | `/api/v1/auth/forgot-password` | — | no |
| POST | `/api/v1/auth/reset-password` | — | no |
| GET | `/api/v1/auth/me` | JWT | — |
| POST | `/api/v1/organizations` | — (sign-up) | yes |
| GET | `/api/v1/organizations/{organizationId}` | `organizations.read` | — |
| PUT | `/api/v1/organizations/{organizationId}` | `organizations.update` | — |
| PATCH | `/api/v1/organizations/{organizationId}/settings` | `organizations.settings.update` | — |
| DELETE | `/api/v1/organizations/{organizationId}` | `organizations.delete` (Owner) | — |
| GET | `/api/v1/organizations/{organizationId}/users` | `users.read` | — |
| POST | `/api/v1/organizations/{organizationId}/users/invite` | `users.invite` | yes |
| GET | `/api/v1/organizations/{organizationId}/users/{userId}` | `users.read` | — |
| PATCH | `/api/v1/organizations/{organizationId}/users/{userId}` | `users.update` | — |
| DELETE | `/api/v1/organizations/{organizationId}/users/{userId}` | `users.delete` | — |
| POST | `/api/v1/organizations/{organizationId}/users/{userId}/roles` | `roles.assign` | — |
| GET | `/api/v1/organizations/{organizationId}/roles` | `roles.read` | — |
| GET | `/api/v1/organizations/{organizationId}/agents` | `agents.read` | — |
| POST | `/api/v1/organizations/{organizationId}/agents` | `agents.create` | yes |
| GET | `/api/v1/organizations/{organizationId}/agents/{agentId}` | `agents.read` | — |
| PUT | `/api/v1/organizations/{organizationId}/agents/{agentId}` | `agents.update` | — |
| PATCH | `/api/v1/organizations/{organizationId}/agents/{agentId}` | `agents.configure` | — |
| DELETE | `/api/v1/organizations/{organizationId}/agents/{agentId}` | `agents.delete` | — |
| GET | `/api/v1/organizations/{organizationId}/agents/{agentId}/executions` | `executions.read` | — |
| GET | `/api/v1/organizations/{organizationId}/agents/types` | `agents.read` | — |
| GET | `/api/v1/organizations/{organizationId}/tools` | `tools.read` | — |
| PATCH | `/api/v1/organizations/{organizationId}/tools/{tool}` | `tools.configure` | — |
| GET | `/api/v1/organizations/{organizationId}/workflows` | `workflows.read` | — |
| POST | `/api/v1/organizations/{organizationId}/workflows` | `workflows.create` | yes |
| GET | `/api/v1/organizations/{organizationId}/workflows/{workflowId}` | `workflows.read` | — |
| PUT | `/api/v1/organizations/{organizationId}/workflows/{workflowId}` | `workflows.update` | — |
| PATCH | `/api/v1/organizations/{organizationId}/workflows/{workflowId}` | `workflows.update` | — |
| DELETE | `/api/v1/organizations/{organizationId}/workflows/{workflowId}` | `workflows.delete` | — |
| POST | `/api/v1/organizations/{organizationId}/workflows/{workflowId}/execute` | `workflows.execute` | yes |
| GET | `/api/v1/organizations/{organizationId}/executions` | `executions.read` | — |
| GET | `/api/v1/organizations/{organizationId}/executions/{executionId}` | `executions.read` | — |
| POST | `/api/v1/organizations/{organizationId}/executions/{executionId}/pause` | `workflows.execute` | — |
| POST | `/api/v1/organizations/{organizationId}/executions/{executionId}/resume` | `workflows.execute` | — |
| POST | `/api/v1/organizations/{organizationId}/executions/{executionId}/cancel` | `workflows.cancel` / `executions.cancel` | — |
| POST | `/api/v1/organizations/{organizationId}/executions/{executionId}/retry` | `executions.retry` | yes |
| GET | `/api/v1/organizations/{organizationId}/executions/{executionId}/steps/{stepId}` | `executions.read` | — |
| GET | `/api/v1/organizations/{organizationId}/knowledge/documents` | `knowledge.read` | — |
| POST | `/api/v1/organizations/{organizationId}/knowledge/documents` | `knowledge.upload` | yes |
| GET | `/api/v1/organizations/{organizationId}/knowledge/documents/{documentId}` | `knowledge.read` | — |
| POST | `/api/v1/organizations/{organizationId}/knowledge/ask` | `knowledge.ask` | yes |
| DELETE | `/api/v1/organizations/{organizationId}/knowledge/documents/{documentId}` | `knowledge.delete` | — |
| GET | `/api/v1/organizations/{organizationId}/knowledge/documents/{documentId}/versions` | `knowledge.versions.read` | — |
| GET | `/api/v1/organizations/{organizationId}/knowledge/documents/{documentId}/chunks` | `knowledge.read` | — |
| GET | `/api/v1/organizations/{organizationId}/conversations` | `memory.read` | — |
| GET | `/api/v1/organizations/{organizationId}/conversations/{conversationId}` | `memory.read` | — |
| DELETE | `/api/v1/organizations/{organizationId}/conversations/{conversationId}` | `memory.delete` | — |
| GET | `/api/v1/organizations/{organizationId}/memory/entries` | `memory.read` | — |
| DELETE | `/api/v1/organizations/{organizationId}/memory/entries/{entryId}` | `memory.delete` | — |
| GET | `/api/v1/organizations/{organizationId}/tasks` | `tasks.read` | — |
| POST | `/api/v1/organizations/{organizationId}/tasks` | `tasks.create` | yes |
| GET | `/api/v1/organizations/{organizationId}/tasks/{taskId}` | `tasks.read` | — |
| PATCH | `/api/v1/organizations/{organizationId}/tasks/{taskId}` | `tasks.update` | — |
| DELETE | `/api/v1/organizations/{organizationId}/tasks/{taskId}` | `tasks.delete` | — |
| POST | `/api/v1/organizations/{organizationId}/tasks/{taskId}/assign` | `tasks.assign` | — |
| GET | `/api/v1/organizations/{organizationId}/approvals` | `approvals.read` | — |
| GET | `/api/v1/organizations/{organizationId}/approvals/{approvalId}` | `approvals.read` | — |
| POST | `/api/v1/organizations/{organizationId}/approvals/{approvalId}/decide` | `approvals.decide` (Owner/Admin) | yes |
| GET | `/api/v1/organizations/{organizationId}/approvals/{approvalId}/audit` | `approvals.read` | — |
| GET | `/api/v1/organizations/{organizationId}/monitoring/overview` | `monitoring.read` | — |
| GET | `/api/v1/organizations/{organizationId}/monitoring/audit-log` | `monitoring.read` | — |
| GET | `/api/v1/organizations/{organizationId}/monitoring/executions/stats` | `monitoring.read` | — |
| GET | `/api/v1/organizations/{organizationId}/monitoring/agents/stats` | `monitoring.read` | — |
| GET | `/api/v1/organizations/{organizationId}/monitoring/health` | `monitoring.read` | — |
| GET | `/api/v1/organizations/{organizationId}/billing` | `billing.read` | — |
| PATCH | `/api/v1/organizations/{organizationId}/billing` | `billing.update` (Owner) | — |
| GET | `/api/v1/organizations/{organizationId}/billing/usage` | `billing.read` | — |

## 17. Cross-references

- Messaging (RabbitMQ events, Redis, SignalR hubs) that carries the
  asynchronous results of these endpoints — executions, approvals,
  document ingestion: `02-messaging-contracts.md`.
- The event names in that file (`execution.started`,
  `execution.step.completed`, `approval.requested`, etc.) use the same
  status values, IDs, and field names as this file. If a name differs
  between the two files, that is a defect in the docs, not a second
  contract.

## 18. Open items (decisions still needed — not part of this contract)

1. Exact rate-limit values per endpoint (configuration, §3.4).
2. Access-token and refresh-token lifetimes (configuration).
3. Password policy details (minimum length, complexity).
4. Retention periods for executions, conversations, memory entries,
   and audit logs.
5. Billing plan prices and limits beyond the placeholder values in §15.
6. Whether a platform-level (multi-organisation) admin role exists —
   v1 has none.

> None of the above may be invented by implementers. Each needs a
> locked decision before implementation.
