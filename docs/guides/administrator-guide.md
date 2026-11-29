# Administrator guide (Phase 8)

For the person who runs a NEXUS AI organisation (usually the Owner).
Operator topics (install, backup, upgrade) live in
`docs/runbooks/operations.md`; this guide is about running the
organisation inside the product.

## 1. Organisations

- An organisation is created at sign-up (POST `/api/v1/organizations`
  in the UI: register). The creator becomes the first **Owner**.
- One organisation = one tenant. Data never crosses organisations:
  every list, search, execution, document and audit row is scoped to
  the organisation you are signed into. There is no "view another
  org" feature — that is the isolation guarantee, not a missing page.
- Organisation settings (default language, etc.) are under Settings.
  Deleting an organisation is a destructive, two-approver action
  (see §4) and its data is hard-deleted 90 days after soft delete
  (retention, §5).

## 2. Users, roles & permissions

Invite users from the Users page (Owner/Admin). Each user has exactly
the permissions of their roles; the server enforces every permission
— the UI only hides buttons.

| Role | Can do (summary) |
|---|---|
| Owner | Everything (`*`), including deleting the organisation and assigning roles. |
| Admin | Everything except deleting the organisation. |
| Member | Use agents, tools, knowledge, workflows, executions. **Cannot** read the audit log / monitoring (`monitoring.read`), cannot manage users or roles, cannot approve. |
| Viewer | Read-only + **can** read monitoring and the audit log (`monitoring.read`). Cannot run, change or approve anything. |

Rules that surprise people:
- A Member cannot see the Monitoring page at all — that is by design
  (audit data is sensitive). Give them Viewer if they need to read
  it, not Member.
- A user can always read and update their **own** record, whatever
  their role.
- Roles are assigned per organisation. Removing a user's last
  membership starts the 30-day clock to anonymisation (§5).

## 3. Agents, tools & workflows

- Agents (Supervisor, Planning, Research, Analyst, Developer,
  Database, Testing, Reviewer, Documentation) run with the tools in
  their declared set — an agent cannot call a tool outside its set,
  whatever the model says.
- Tools: Web Search, Email, Database (read-only). Email always needs
  a human approval before it sends (see §4). The Database tool only
  runs allow-listed, parameterised templates — it cannot run
  arbitrary SQL.
- Workflows are JSON definitions (a form in the UI, not a visual
  builder — that is a known Phase 7 limitation). A workflow run can be
  paused, resumed, retried from its checkpoint, or cancelled.

## 4. Approvals (including two-approver)

Any action the system marks sensitive stops and waits for a human:

1. The execution pauses with status `waiting_approval`.
2. The approver (default: the organisation Owner/Admin — a single
   approver) sees it on the Approvals page with the full context.
3. They **approve**, **reject**, or **send back for modification**
   (with a note; the agent regenerates once).
4. The decision is written to the audit log and to the approval's own
   history (Approval detail page → audit).

Rules:
- **Approval expires after 24 hours.** An expired approval is
  recorded (`approval.expired`) and the step must be re-requested.
- **Two approvers** are required for financial actions and for
  deletion. The two approvals must come from **two different people**
  — the same person approving twice is rejected (409) and does not
  count. The first approval is recorded but the execution stays
  waiting until the second approval arrives. Rejecting, or asking
  for a modification, is decisive on its own: one is enough.
- Every decision, expiry and modification request is in the audit
  log (Monitoring → Audit log) — that is the record if a decision is
  ever questioned.

## 5. Retention policies

Data is kept exactly as long as `docs/database/02-entities.md` §4
says, then the purge removes it (operator-owned, disabled + dry-run
by default — see `docs/runbooks/operations.md` §9):

- Tasks, executions, approvals: 2 years after completion/decision.
- Audit logs: 2 years minimum, then an audited admin purge.
- Knowledge: previous versions 90 days after superseding; deleted
  documents 30 days after soft delete.
- Memories: conversation 90 days after last access, episodic 1 year.
- Users: anonymised 30 days after their last membership ends
  (name/email replaced, never hard-deleted while audit rows
  reference them).
- Organisations: 90 days after soft delete, with all child data.
- Plans / subscriptions / invoices: 7 years (billing records).

If a user asks "delete all my data", the honest answer is: membership
removal starts anonymisation in 30 days; audit rows that reference
them are kept for the 2-year audit minimum and contain no personal
content beyond the user id.

## 6. Monitoring (what to look at, and when)

- **Monitoring page** (Owner/Admin/Viewer): service health (§14.5),
  execution/token/approval/knowledge totals for the current month,
  and the audit log (newest first, filterable by action, actor,
  resource, date).
- **Look daily:** health green; no jump in failed executions or
  failed documents; no approval older than 12 hours.
- **Look weekly:** token totals (the usage billing will later be
  built on), approval expiries, retention purge rows.
- Alert definitions and the induced-failure drill are in
  `docs/observability/dashboards-alerts.md`.

## 7. Security notes for admins

- Passwords: change them under Settings; a forgotten password uses
  the reset flow (email). There is no admin "set a user's password".
- Sessions: access tokens last 15 minutes; refresh tokens rotate on
  every use. "Log out everywhere" revokes all refresh tokens.
- Tokens live in browser localStorage (accepted risk — see
  `docs/security/phase8-security-review.md`). Practical rules: never
  open the admin console on a shared computer, keep the browser
  updated, and report any unexpected "you were logged in elsewhere"
  behaviour immediately — refresh-token reuse revokes the whole
  token family and is visible in the audit log (`auth.login` rows
  from an unfamiliar IP).
- The audit log is the record of who did what. It cannot be edited
  or deleted from the UI.
