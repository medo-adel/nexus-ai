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
