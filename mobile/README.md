# NEXUS AI mobile app (Phase 7B)

Ionic + Capacitor app reusing the **same versioned API** as the web app
(`/api/v1`, same `ApiClient`/auth/i18n/SignalR code — copied from
`frontend/`, see "Sharing" below). No mobile-only backend endpoint exists.

## Scope (mobile-appropriate only)

- Authentication (login, token refresh handling)
- Knowledge Assistant Q&A with citations + report view
- Approval inbox (approve / reject / request-modification, 24h expiry
  countdown, two-approver received-vs-required display)
- Execution status view (status, current agent, steps, token usage,
  cost estimate, error details, live updates via SignalR)

**Not on mobile:** organization/user/role administration, agent
configuration, workflow definition/execution, knowledge upload and
document management, monitoring, tasks. Those are web-first (Phase 7A);
add them only if Mohamed decides so.

## How the phone reaches the local server (LAN mechanism)

This is a **local-Docker product**: the API runs on Mohamed's device
(`http://localhost:5000` on the host). A phone cannot reach the host's
`localhost` — `localhost` on the phone is the phone itself. The mechanism
is:

1. The phone and the host must be on the **same Wi-Fi / LAN**.
2. Find the host's LAN IP (PowerShell on the host):
   ```powershell
   (Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' }).IPAddress
   ```
   Example result: `192.168.1.10`.
3. Set the API base URL to that IP **with the same port 5000**:
   ```json
   // mobile/src/assets/app-config.json
   { "apiBaseUrl": "http://192.168.1.10:5000", "signalRBaseUrl": "http://192.168.1.10:5000" }
   ```
   That file is the **single config value** for the API base URL (loaded
   at startup by `AppConfigService`; no rebuild of the web code is needed,
   but the mobile app must be rebuilt/synced after changing it — see below).
4. Windows Firewall must allow inbound TCP 5000 on the host (Docker
   publishes the port, but the firewall can still block LAN traffic):
   ```powershell
   New-NetFirewallRule -DisplayName "NEXUS API LAN" -Direction Inbound -Protocol TCP -LocalPort 5000 -Action Allow
   ```
5. Verify from the phone's browser first: open
   `http://192.168.1.10:5000/health` — it must answer. If it does not,
   the app cannot work either; fix the network/firewall first.

## Offline / unreachable-server behaviour

- If the API is unreachable, every screen shows the network error
  (`errors.networkError`: "Cannot reach the server…") — no cached data
  is shown as if it were live, and no fake content is invented.
- Login fails with the same message when the server cannot be reached.
- SignalR disconnects are tolerated: the app falls back to REST
  (polling on the Q&A screen, manual refresh elsewhere) and reconnects
  automatically when the server comes back.
- There is **no offline queue and no offline data** in Phase 7B: an
  approval decision or a question is only sent when the server is
  reachable; if the send fails, the error is shown and nothing is
  recorded as done.

## How to run (on Mohamed's device)

```powershell
cd mobile
npm install

# 1. Web preview in the browser (fastest check; uses the same config file):
npm run serve
#    → http://localhost:8100

# 2. On a physical device (Android):
#    a. Edit src/assets/app-config.json to the host LAN IP (see above).
#    b. Build + sync the native shell (first time: npx cap add android):
npm run build
npx cap sync
npx cap open android
#    Then run from Android Studio on a device/emulator on the same LAN.
```

No app-store release plan and no production hosting exist in this phase
(Phase 8). The `android/` folder is created by `npx cap add android`
on the device and is not committed here.

## Sharing with web (decision)

There is no shared Angular workspace library in Phase 7 (creating one
would restructure the repo). Instead the mobile app carries **copies**
of the contract-faithful code from `frontend/`, each marked
`COPIED from frontend/...` at the top:

- `src/app/core/` — config, ApiClient + models, auth (+ interceptor,
  guards), i18n, theme, SignalR (identical behaviour to web).
- `src/app/features/{knowledge,approvals,executions}/*.service.ts` —
  the same service code as web.
- `src/assets/i18n/ar.json` + `en.json` — identical to web (348 keys).

Rule: the API contract (`docs/api/01-rest-api-contracts.md`) is the
source of truth. If the web copy of any of these files changes, copy it
here too. The only intentional difference is the theme service, which
also toggles Ionic's `ion-palette-dark` class.

## Dependency versions (verified by `npm install` + `ng build` in this VM)

Angular 20.2.4, Ionic 8.8.21, Capacitor core/cli 8.6.3,
@microsoft/signalr 9.0.19, TypeScript 5.8.3. See `package-lock.json`.
`node_modules/` is removed before handover; run `npm install` on the
target device.
