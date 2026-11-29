import { Component, inject } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';
import { IonApp, IonRouterOutlet, IonFooter, IonToolbar, IonButton } from '@ionic/angular/standalone';
import { AuthService } from './core/auth/auth.service';
import { TranslateService } from './core/i18n/translate.service';
import { SignalRService } from './core/signalr/signalr.service';
import { TranslatePipe } from './core/i18n/translate.pipe';

/** Mobile shell: router outlet + bottom nav (only when authenticated). */
@Component({
  selector: 'app-root',
  standalone: true,
  imports: [IonApp, IonRouterOutlet, IonFooter, IonToolbar, IonButton, RouterOutlet, RouterLink, TranslatePipe],
  template: `
    <ion-app>
      <ion-router-outlet></ion-router-outlet>
      @if (auth.isAuthenticated()) {
        <ion-footer>
          <ion-toolbar>
            <ion-button fill="clear" routerLink="/knowledge/ask">{{ 'knowledge.ask' | t }}</ion-button>
            <ion-button fill="clear" routerLink="/approvals">{{ 'nav.approvals' | t }}</ion-button>
            <ion-button fill="clear" routerLink="/executions">{{ 'nav.executions' | t }}</ion-button>
            <ion-button fill="clear" (click)="switchLang()">{{ otherLangLabel() }}</ion-button>
            <ion-button fill="clear" (click)="logout()">{{ 'nav.logout' | t }}</ion-button>
          </ion-toolbar>
        </ion-footer>
      }
    </ion-app>
  `,
})
export class AppComponent {
  readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslateService);
  private readonly signalr = inject(SignalRService);

  constructor() {
    if (this.auth.isAuthenticated()) void this.signalr.start();
  }

  otherLangLabel(): string {
    return this.i18n.currentLang === 'ar' ? 'English' : 'العربية';
  }

  switchLang(): void {
    void this.i18n.setLang(this.i18n.currentLang === 'ar' ? 'en' : 'ar');
  }

  logout(): void {
    void this.signalr.stop();
    this.auth.logout();
  }
}
