# NEXUS AI portal — frontend (Phase 7, web)

Angular 20 web application for the whole product: auth, organization/user/role
administration, agents, workflows, executions (live), knowledge upload +
Knowledge Assistant Q&A with citations and report view, approval inbox,
tasks, monitoring, settings. Arabic (default) + English, dark/light themes,
SignalR live updates.

## What it is NOT

- No new backend features were invented for the UI. Every screen calls only
  versioned endpoints from `docs/api/01-rest-api-contracts.md` (`/api/v1`),
  through the typed `ApiClient` (`src/app/core/http/api-client.ts`).
- The backend has **no Monitoring or Billing controller** (contract §§14–15
  unimplemented — Phase 6 gap, see `docs/handover/phase7.md`). The dashboard
  and monitoring screens therefore derive their numbers from the existing
  executions / approvals / agents / knowledge list endpoints, and the audit
  log is shown as unavailable instead of faked. Per-approval decision
  history (§13.6) works and is shown on approval detail pages.

## How to run (on Mohamed's device)

```powershell
cd frontend
npm install
npm start
```

Then open http://localhost:4200 — log in with an organization Owner account.
The API must be running on http://localhost:5000 (see the repo runbook).

## Configuration — the one seam

The API base URL comes from **`src/assets/app-config.json`**
(`apiBaseUrl`, `signalRBaseUrl`), loaded at bootstrap by
`AppConfigService`. The shipped default is `http://localhost:5000`
(the locked local port). No feature code hardcodes a host: `grep -r
localhost src/app` shows only that config file and its fallback default.
To point the built app at another host, edit that one JSON file — no
rebuild is needed (it is a runtime asset, copied to `dist/`).

## Scripts

| Command | What it does |
| --- | --- |
| `npm start` | `ng serve` on port 4200 |
| `npm run build` | Production build into `dist/nexus-portal` |
| `npm test` | Karma/Jasmine unit tests (needs Chrome — see below) |
| `npm run test:e2e` | Playwright E2E (mocked API) — see below |

## Tests

- **Unit** (`src/**/*.spec.ts`, Karma/Jasmine): error-envelope mapping,
  i18n dictionary loading/fallback, knowledge file validation (50 MB /
  types), auth JWT permission extraction. Run `npm test`.
- **E2E** (`e2e/`, Playwright): the first-use-case flow (login → upload →
  ask → cited answer → report) and the approval flow (inbox → approve).
  They run against **mocked API responses** (`page.route`), not the live
  stack. To run them against the real local stack, remove the mocks in
  `e2e/*.spec.ts` and start the Docker stack first (see
  `docs/handover/phase7.md` §5).
- Chrome is required for `npm test` and for Playwright. If Chrome is not
  installed: `npx playwright install chromium`, then set `CHROME_BIN` to
  the installed Chromium path for Karma.

## i18n — decision

JSON dictionaries (`src/assets/i18n/ar.json` + `en.json`, 348 keys each,
identical key sets) loaded at runtime by `TranslateService` — chosen over
Angular `$localize` because the Phase 1 folder tree already expects these
two files, and switching language needs no rebuild. Arabic is the default
(RTL via `document.dir`); per-user override is persisted in localStorage
and applied from the JWT at login (`user_lang`, else org `org_lang`).

## SignalR

`SignalRService` connects to `/hubs/executions`, `/hubs/approvals`,
`/hubs/notifications` with automatic reconnect. One backend deviation is
handled: the backend sends `document.status_changed`, not the contract's
`document.ingestion_completed` / `document.ingestion_failed` — the client
subscribes to both names. SignalR is a notification channel only; REST
is always the source of truth on reconnect.

## Dependency versions (verified by `npm install` + `ng build` in this VM)

Angular 20.2.4, Angular Material/CDK 20.2.14, @microsoft/signalr 9.0.19,
TypeScript 5.8.3, Playwright 1.65.1. See `package-lock.json` for the exact
tree. `node_modules/` is removed before handover; run `npm install` on
the target device.

## Notes

- Workflow `PUT` returns a **new id** (new version) — the UI uses the id
  the server returns (Phase 6 handover §6.4).
- Pause/resume are between-steps only; resuming a Pause-expired execution
  is not supported (Phase 6 open issue 19) — the UI says so instead of
  offering a resume button that would 409.
- Token storage: access + refresh tokens in `localStorage` (no httpOnly
  cookie exists in the v1 contract). UI permission checks hide actions;
  the server enforces every permission.
