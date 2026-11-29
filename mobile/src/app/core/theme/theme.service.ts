/* COPIED from frontend/src/app/core (same path) — Phase 7 sharing decision:
 * no shared Angular workspace library exists in Phase 7, so the mobile app
 * carries a copy of the contract-faithful core (ApiClient, auth, i18n,
 * SignalR). The API contract (docs/api/01-rest-api-contracts.md) is the
 * source of truth; if the web copy changes, copy it here too. */
import { Injectable, signal } from '@angular/core';

export type Theme = 'light' | 'dark';
const THEME_KEY = 'nexus.theme';

/** Dark/light theme, persisted; applied as .dark-theme on <html> (see styles.scss). */
@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly themeSignal = signal<Theme>(this.readStored());

  readonly theme = this.themeSignal.asReadonly();

  constructor() {
    this.apply(this.themeSignal());
  }

  toggle(): void {
    this.set(this.themeSignal() === 'dark' ? 'light' : 'dark');
  }

  set(theme: Theme): void {
    localStorage.setItem(THEME_KEY, theme);
    this.themeSignal.set(theme);
    this.apply(theme);
  }

  private apply(theme: Theme): void {
    document.documentElement.classList.toggle('dark-theme', theme === 'dark');
    // Ionic dark palette (ion-palette-dark) + app tokens share the same toggle.
    document.body.classList.toggle('ion-palette-dark', theme === 'dark');
  }

  private readStored(): Theme {
    const stored = localStorage.getItem(THEME_KEY);
    if (stored === 'dark' || stored === 'light') return stored;
    return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
  }
}
