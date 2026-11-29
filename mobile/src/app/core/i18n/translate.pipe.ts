/* COPIED from frontend/src/app/core (same path) — Phase 7 sharing decision:
 * no shared Angular workspace library exists in Phase 7, so the mobile app
 * carries a copy of the contract-faithful core (ApiClient, auth, i18n,
 * SignalR). The API contract (docs/api/01-rest-api-contracts.md) is the
 * source of truth; if the web copy changes, copy it here too. */
import { Pipe, PipeTransform, inject } from '@angular/core';
import { TranslateService } from './translate.service';

/** Usage: {{ 'nav.dashboard' | t }} — re-evaluates when the language signal changes. */
@Pipe({ name: 't', standalone: true, pure: false })
export class TranslatePipe implements PipeTransform {
  private readonly i18n = inject(TranslateService);

  transform(key: string, params?: Record<string, string | number>): string {
    // Read the signal so Angular re-renders this pipe on language change.
    void this.i18n.lang();
    return this.i18n.t(key, params);
  }
}
