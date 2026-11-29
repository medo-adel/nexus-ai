/* COPIED from frontend/src/app/core (same path) — Phase 7 sharing decision:
 * no shared Angular workspace library exists in Phase 7, so the mobile app
 * carries a copy of the contract-faithful core (ApiClient, auth, i18n,
 * SignalR). The API contract (docs/api/01-rest-api-contracts.md) is the
 * source of truth; if the web copy changes, copy it here too. */
import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';

/**
 * Runtime configuration (single seam for the API base URL).
 * Loaded once at bootstrap from `assets/app-config.json` (see main.ts).
 * Feature code must NEVER hardcode localhost:5000 — it reads this service.
 * Default matches the locked local ports (contract §1.1): API on :5000.
 * For a Docker build the file can be replaced without rebuilding the app.
 */
export interface AppConfig {
  apiBaseUrl: string;
  signalRBaseUrl: string;
}

export const DEFAULT_CONFIG: AppConfig = {
  apiBaseUrl: 'http://localhost:5000',
  signalRBaseUrl: 'http://localhost:5000',
};

@Injectable({ providedIn: 'root' })
export class AppConfigService {
  private readonly http = inject(HttpClient);
  private config: AppConfig = { ...DEFAULT_CONFIG };
  private loaded = false;

  async load(): Promise<void> {
    if (this.loaded) return;
    try {
      const cfg = await firstValueFrom(
        this.http.get<AppConfig>('assets/app-config.json'),
      );
      if (cfg?.apiBaseUrl) {
        this.config = {
          apiBaseUrl: cfg.apiBaseUrl.replace(/\/$/, ''),
          signalRBaseUrl: (cfg.signalRBaseUrl ?? cfg.apiBaseUrl).replace(/\/$/, ''),
        };
      }
    } catch {
      // No config file (or fetch failed): keep the localhost default.
      this.config = { ...DEFAULT_CONFIG };
    }
    this.loaded = true;
  }

  get apiBaseUrl(): string {
    return this.config.apiBaseUrl;
  }

  get signalRBaseUrl(): string {
    return this.config.signalRBaseUrl;
  }

  /** Versioned API root, e.g. http://localhost:5000/api/v1 */
  get apiV1(): string {
    return `${this.config.apiBaseUrl}/api/v1`;
  }
}
