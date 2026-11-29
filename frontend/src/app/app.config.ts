import { APP_INITIALIZER, ApplicationConfig } from '@angular/core';
import { provideRouter } from '@angular/router';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideAnimations } from '@angular/platform-browser/animations';
import { routes } from './app.routes';
import { authInterceptor } from './core/auth/auth.interceptor';
import { AppConfigService } from './core/config/app-config.service';
import { TranslateService } from './core/i18n/translate.service';

/**
 * Bootstrap: load runtime config (assets/app-config.json) first, then the
 * default Arabic dictionary. Language is re-resolved at login from the JWT
 * (per-user user_lang, else org org_lang).
 */
export function initApp(config: AppConfigService, i18n: TranslateService): () => Promise<void> {
  return async () => {
    await config.load();
    const initial = i18n.resolveInitial('ar');
    await i18n.load(initial);
  };
}

export const appConfig: ApplicationConfig = {
  providers: [
    provideRouter(routes),
    provideHttpClient(withInterceptors([authInterceptor])),
    provideAnimations(),
    {
      provide: APP_INITIALIZER,
      useFactory: initApp,
      deps: [AppConfigService, TranslateService],
      multi: true,
    },
  ],
};
