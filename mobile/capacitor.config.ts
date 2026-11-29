import type { CapacitorConfig } from '@capacitor/cli';

/**
 * Capacitor shell (Phase 7B). The app is the Angular build in `www/`.
 * The API base URL is NOT here — it is the runtime config value in
 * `src/assets/app-config.json` (`apiBaseUrl`), so the same build can point
 * at a different host by editing one file and running `npx cap sync`.
 * On a physical device that value MUST be the host's LAN IP, e.g.
 * http://192.168.1.10:5000 — `localhost` on the phone is the phone itself.
 * `server.cleartext: true` allows plain http:// to the local LAN host
 * (local-Docker product; no TLS in Phase 7).
 */
const config: CapacitorConfig = {
  appId: 'ai.nexus.mobile',
  appName: 'NEXUS AI',
  webDir: 'www',
  server: { cleartext: true },
};

export default config;
