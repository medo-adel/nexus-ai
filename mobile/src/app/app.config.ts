import { APP_INITIALIZER, ApplicationConfig } from '@angular/core';
import { provideRouter } from '@angular/router';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideIonicAngular } from '@ionic/angular/standalone';
import { routes } from './app.routes';
import { authInterceptor } from './core/auth/auth.interceptor';
import { AppConfigService } from './core/config/app-config.service';
import { TranslateService } from './core/i18n/translate.service';

export function initApp(config: AppConfigService, i18n: TranslateService): () => Promise<void> {
  return async () => {
    await config.load();
    await i18n.load(i18n.resolveInitial('ar'));
  };
}

export const appConfig: ApplicationConfig = {
  providers: [
    provideRouter(routes),
    provideHttpClient(withInterceptors([authInterceptor])),
    provideIonicAngular({ mode: 'md' }),
    {
      provide: APP_INITIALIZER,
      useFactory: initApp,
      deps: [AppConfigService, TranslateService],
      multi: true,
    },
  ],
};
