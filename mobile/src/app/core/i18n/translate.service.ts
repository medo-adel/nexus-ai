/* COPIED from frontend/src/app/core (same path) — Phase 7 sharing decision:
 * no shared Angular workspace library exists in Phase 7, so the mobile app
 * carries a copy of the contract-faithful core (ApiClient, auth, i18n,
 * SignalR). The API contract (docs/api/01-rest-api-contracts.md) is the
 * source of truth; if the web copy changes, copy it here too. */
import { Injectable, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';

export type SupportedLang = 'ar' | 'en';
export const LANG_KEY = 'nexus.lang';

type Dict = Record<string, unknown>;

/**
 * JSON-dictionary i18n (chosen over Angular $localize — see docs/handover/phase7.md):
 * the Phase 1 tree expects assets/i18n/ar.json + en.json, one dictionary per
 * language, loaded at runtime; switching language needs no rebuild.
 * Arabic is the default (locked decision). RTL is applied via document.dir.
 * Per-user override is persisted in localStorage; the org default comes from
 * the JWT org_lang claim / org settings and is applied at login.
 */
@Injectable({ providedIn: 'root' })
export class TranslateService {
  private readonly http = inject(HttpClient);
  private readonly dicts = new Map<SupportedLang, Dict>();
  private readonly langSignal = signal<SupportedLang>('ar');

  readonly lang = this.langSignal.asReadonly();

  get currentLang(): SupportedLang {
    return this.langSignal();
  }

  /** Initial language: stored per-user override, else org default, else Arabic. */
  resolveInitial(orgDefault: SupportedLang): SupportedLang {
    const stored = localStorage.getItem(LANG_KEY);
    if (stored === 'ar' || stored === 'en') return stored;
    return orgDefault;
  }

  async load(lang: SupportedLang): Promise<void> {
    if (!this.dicts.has(lang)) {
      try {
        const dict = await firstValueFrom(this.http.get<Dict>(`assets/i18n/${lang}.json`));
        this.dicts.set(lang, dict ?? {});
      } catch {
        this.dicts.set(lang, {});
      }
    }
    this.apply(lang);
  }

  async setLang(lang: SupportedLang, persist = true): Promise<void> {
    if (persist) localStorage.setItem(LANG_KEY, lang);
    await this.load(lang);
  }

  /** Switch without persisting (e.g. previewing the org default). */
  async preview(lang: SupportedLang): Promise<void> {
    await this.load(lang);
  }

  t(key: string, params?: Record<string, string | number>): string {
    const dict = this.dicts.get(this.langSignal());
    let value = lookup(dict, key);
    if (value === undefined) {
      // Fallback: other language, then the key itself (never blank UI).
      const other: SupportedLang = this.langSignal() === 'ar' ? 'en' : 'ar';
      value = lookup(this.dicts.get(other), key) ?? key;
    }
    if (params) {
      for (const [k, v] of Object.entries(params)) {
        value = value.replaceAll(`{{${k}}}`, String(v));
      }
    }
    return value;
  }

  private apply(lang: SupportedLang): void {
    this.langSignal.set(lang);
    document.documentElement.lang = lang;
    document.documentElement.dir = lang === 'ar' ? 'rtl' : 'ltr';
  }
}

function lookup(dict: Dict | undefined, key: string): string | undefined {
  let node: unknown = dict;
  for (const part of key.split('.')) {
    if (node === null || typeof node !== 'object') return undefined;
    node = (node as Dict)[part];
  }
  return typeof node === 'string' ? node : undefined;
}
