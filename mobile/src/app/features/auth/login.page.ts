import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { IonButton, IonCard, IonCardContent, IonCardHeader, IonCardTitle, IonContent, IonHeader, IonInput, IonItem, IonLabel, IonSpinner, IonTitle, IonToolbar } from '@ionic/angular/standalone';
import { AuthService } from '../../core/auth/auth.service';
import { TranslateService } from '../../core/i18n/translate.service';
import { SignalRService } from '../../core/signalr/signalr.service';
import { ApiError } from '../../core/http/models';
import { TranslatePipe } from '../../core/i18n/translate.pipe';

/** Mobile login — same /api/v1/auth/login contract as web. */
@Component({
  selector: 'app-login',
  standalone: true,
  imports: [ReactiveFormsModule, IonButton, IonCard, IonCardContent, IonCardHeader, IonCardTitle, IonContent, IonHeader, IonInput, IonItem, IonLabel, IonSpinner, IonTitle, IonToolbar, TranslatePipe],
  template: `
    <ion-header><ion-toolbar><ion-title>{{ 'app.title' | t }}</ion-title></ion-toolbar></ion-header>
    <ion-content class="ion-padding">
      <ion-card>
        <ion-card-header><ion-card-title>{{ 'auth.login' | t }}</ion-card-title></ion-card-header>
        <ion-card-content>
          <form [formGroup]="form" (ngSubmit)="submit()">
            <ion-item>
              <ion-label position="stacked">{{ 'auth.email' | t }}</ion-label>
              <ion-input type="email" formControlName="email" autocomplete="username"></ion-input>
            </ion-item>
            <ion-item>
              <ion-label position="stacked">{{ 'auth.password' | t }}</ion-label>
              <ion-input type="password" formControlName="password" autocomplete="current-password"></ion-input>
            </ion-item>
            @if (error()) { <p class="error">{{ error() }}</p> }
            <ion-button expand="block" type="submit" [disabled]="form.invalid || busy()">
              @if (busy()) { <ion-spinner></ion-spinner> } {{ 'auth.loginButton' | t }}
            </ion-button>
          </form>
          <ion-button fill="clear" expand="block" (click)="switchLang()">{{ otherLangLabel() }}</ion-button>
        </ion-card-content>
      </ion-card>
      <p class="muted">{{ 'app.tagline' | t }}</p>
    </ion-content>
  `,
})
export class LoginPage {
  private readonly fb = inject(FormBuilder);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslateService);
  private readonly signalr = inject(SignalRService);

  readonly form = this.fb.group({
    email: ['', [Validators.required, Validators.email]],
    password: ['', Validators.required],
  });
  readonly busy = signal(false);
  readonly error = signal('');

  otherLangLabel(): string {
    return this.i18n.currentLang === 'ar' ? 'English' : 'العربية';
  }

  switchLang(): void {
    void this.i18n.setLang(this.i18n.currentLang === 'ar' ? 'en' : 'ar');
  }

  submit(): void {
    if (this.form.invalid) return;
    this.busy.set(true);
    this.error.set('');
    const { email, password } = this.form.value;
    this.auth.login(email ?? '', password ?? '').subscribe({
      next: () => {
        const lang = this.auth.userLanguage ?? this.auth.orgLanguage;
        void this.i18n.setLang(lang).then(() => {
          this.busy.set(false);
          void this.signalr.start();
          void this.router.navigate(['/knowledge/ask']);
        });
      },
      error: (err: unknown) => {
        this.busy.set(false);
        this.error.set(err instanceof ApiError && err.status === 401 ? this.i18n.t('auth.loginFailed') : this.i18n.t('errors.networkError'));
      },
    });
  }
}
