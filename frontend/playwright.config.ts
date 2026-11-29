import { defineConfig } from '@playwright/test';

/**
 * E2E (Phase 7): first-use-case flow + approval flow.
 * Runs against MOCKED API responses (page.route) — NOT the live stack —
 * because this VM has no .NET/Docker stack. The same specs run unchanged
 * against the real local stack on Mohamed's device by removing the mocks
 * (see docs/handover/phase7.md §5).
 */
export default defineConfig({
  testDir: './e2e',
  timeout: 60_000,
  retries: 0,
  workers: 1,
  reporter: [['list']],
  use: { baseURL: 'http://localhost:4200', trace: 'on-first-retry' },
  webServer: {
    command: 'npm start',
    url: 'http://localhost:4200/login',
    reuseExistingServer: true,
    timeout: 120_000,
  },
});
