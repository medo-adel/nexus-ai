# API reference (Phase 8 — as implemented)

Concise reference for the versioned REST API (`/api/v1`). The
authoritative contract is `docs/api/01-rest-api-contracts.md`; this
file describes what is **actually implemented**, and flags every place
the implementation differs from the contract text. The exhaustive
endpoint → permission → test table is
`docs/security/endpoint-permission-coverage.md` (generated from the
controllers — 73 endpoints, 0 without a test reference).

## Conventions

- **Base:** `/api/v1/organizations/{organizationId}/...` for
  tenant-scoped resources; `/api/v1/auth/...` for authentication.
- **Auth:** Bearer JWT, access token 15 min, refresh token rotated on
  every use (reuse revokes the whole token family). All tenant
  endpoints require a permission policy (contract §3.3) except the
  bare-`[Authorize]` cases listed in the coverage table (auth
  endpoints, org sign-up, execution cancel's OR-check, self-record
  user reads/updates — permission checked in the handler).
- **Tenant scoping:** the `{organizationId}` in the path must match
  the caller's membership; a valid id from another organisation
  returns 403 (list endpoints) or 404 (single-resource endpoints),
  never the other org's data.
- **Pagination:** `?page=1&pageSize=20` (default 20); responses are
  `{ items, page, pageSize, totalCount, totalPages }` (contract §3.7).
  List sorting defaults to `createdAt:desc` where the contract says so
  (audit log included).
- **Errors:** `{ code, message, traceId }`; `traceId` matches the
  `X-Correlation-Id` response header. Common codes: `validation_error`
  (400), `unauthorized` (401), `forbidden` (403), `not_found` (404),
  `conflict` (409 — e.g. second modification, duplicate approval),
  `approval_expired` (410), `rate_limited` (429 + `Retry-After: 60`).
- **Idempotency:** mutating POSTs that can be retried accept
  `Idempotency-Key` (contract §3.5); the server replays a recorded
  outcome instead of re-running the effect.

## Areas

### Auth (§4)
`POST /auth/login`, `/auth/refresh`, `/auth/logout`,
`/auth/logout-all`, `/auth/change-password`, `/auth/forgot-password`,
`/auth/reset-password`, `GET /auth/me`. Login is limited to 5/min per
IP (429 beyond that). Password reset tokens are single-use.

### Organisations (§5)
`POST /organizations` (sign-up: creates org + first Owner),
`GET/PATCH/DELETE /organizations/{id}`, `PATCH .../settings`.
Owner-only for delete.

### Users & roles (§6)
`GET /users`, `POST /users/invite`, `GET/PATCH/DELETE /users/{id}`,
`POST /users/{id}/roles`, `GET /roles`. A member may read/update
their own record; other users need `users.read` / `users.update`.

### Agents (§7)
`GET /agents`, `POST /agents`, `GET/PUT/PATCH/DELETE /agents/{id}`,
`GET /agents/types`, `GET /agents/{id}/executions`. Agent
create/update/delete write audit rows (`agent.created/updated/deleted`,
Phase 8).

### Tools (§8)
`GET /tools`, `PATCH /tools/{tool}` (configure: enable/disable +
config; writes audit row `tool.configured` — see Differences).

### Executions (§9)
`GET /executions`, `POST /executions` (ad-hoc), `GET /executions/{id}`,
`GET .../steps/{stepId}`, `POST .../pause|resume|cancel|retry`.
Retry is checkpoint-resume (ADR-012): only failed executions, 409
otherwise. Cancel accepts `workflows.cancel` **or**
`executions.cancel`.

### Approvals (§13)
`GET /approvals`, `GET /approvals/{id}`, `POST /approvals/{id}/decide`
(approve / reject / request-modification), `GET /approvals/{id}/audit`.
Decisions: approve, reject, or request-modification (a second
modification on the same step fails the execution, §13.2). Approvals
expire after 24 h (410 on decide; `approval.expired` in the audit
log). Financial/delete steps need **two distinct approvers** (same
person twice → 409).

### Knowledge (§10)
`GET /knowledge/documents`, `POST /knowledge/documents` (upload),
`GET /knowledge/documents/{id}`, `GET .../versions`, `GET .../chunks`,
`DELETE /knowledge/documents/{id}`, `POST /knowledge/ask`.
Ask answers only from retrieved chunks, with citations; no grounding
→ an honest "not found" answer, never invented text.

### Memory (§11)
`GET /memory/conversations`, `GET /memory/entries`,
`DELETE /memory/conversations/{id}`, `DELETE /memory/entries/{id}`.

### Workflows (§12)
`GET /workflows`, `POST /workflows`, `GET/PUT/PATCH/DELETE
/workflows/{id}`, `POST /workflows/{id}/execute`. Authoring is a JSON
definition (form in the UI, not a visual builder — known Phase 7
limitation). `PUT` returns a new workflow id (known behaviour, see
Differences).

### Tasks
`GET /tasks`, `POST /tasks`, `GET/PATCH/DELETE /tasks/{id}`,
`POST /tasks/{id}/assign`.

### Monitoring (§14) — Phase 8 gap-fill
`GET /monitoring/overview` (period defaults to the current calendar
month; executions, tokens, cost estimate `0 USD / local-compute`,
approvals, knowledge, agents),
`GET /monitoring/audit-log` (filters: actorId, action, resourceType,
resourceId, from/to; default sort `createdAt:desc`),
`GET /monitoring/audit-log/{entryId}` (404 for another org's entry),
`GET /monitoring/executions/stats` (groupBy day/week/agentType/
workflowId), `GET /monitoring/agents/stats`,
`GET /monitoring/health` (§14.5 — authenticated, same six checks as
`/ready`). All require `monitoring.read` (Viewer and above; Member
does not hold it).

### Billing (§15) — NOT implemented
No billing endpoints exist. The pricing model is undecided; nothing
here invents one. Per-org usage (the future billing input) is visible
in the monitoring overview.

## Real-time (messaging contracts §5)

SignalR hubs: `/hubs/executions`, `/hubs/approvals`,
`/hubs/notifications`. Events include `execution.status_changed`,
`approval.requested/decided/expired`, and document events — the
backend emits **both** `document.status_changed` (original name) and
the contract names `document.ingestion_completed` /
`document.ingestion_failed` (Phase 8 alignment; the client subscribes
to all three).

## Differences from the contract (implemented behaviour wins)

1. **Monitoring (§14) was missing until Phase 8** — now implemented
   as above; billing (§15) still missing (pricing undecided).
2. **DTO shapes differ from the contract text in places** (Phase 7
   finding, unchanged in Phase 8): the backend's shapes are
   authoritative; the contract text was not rewritten. Notable:
   token usage / cost blocks on executions and overview, approval
   audit entry shape.
3. **Audit action `tool.configured`** is written by tool
   configuration but is **not** in the contract §14.2 fixed action
   set (the contract lists no tool action). Contract-amendment
   needed; the code keeps the row because an audit gap is worse
   than a naming gap.
4. **Audit action names aligned to §14.2 in Phase 8:**
   `approval.approved` / `approval.rejected` /
   `approval.modification_requested` (was `approval.decided`),
   `knowledge.document.uploaded` / `knowledge.document.deleted`
   (was `document.uploaded` / `document.deleted`). The RabbitMQ
   event name `document.uploaded` is unchanged.
5. **`PUT /workflows/{id}` returns a new workflow id** (it creates a
   new version row). Clients must use the returned id.
6. **Execution cancel** accepts `workflows.cancel` OR
   `executions.cancel` (handler check, not a single policy).
7. **No SignalR Redis backplane** (single-instance local
   deployment); **in-memory** dedup/idempotency (single instance);
   **AI internal API has no auth** (localhost only).
