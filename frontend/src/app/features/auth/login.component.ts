import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { AuthService } from '../../core/auth/auth.service';
import { TranslateService } from '../../core/i18n/translate.service';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { SignalRService } from '../../core/signalr/signalr.service';
import { ApiError } from '../../core/http/models';
import { ThemeService } from '../../core/theme/theme.service';

/** Login (contract §4.1). On success: apply org default / per-user language, then start SignalR. */
@Component({
  selector: 'app-login',
  standalone: true,
  imports: [ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatProgressSpinnerModule, TranslatePipe],
  template: `
    <div class="login-wrap">
      <mat-card>
        <mat-card-header>
          <mat-card-title>{{ 'app.title' | t }}</mat-card-title>
          <mat-card-subtitle>{{ 'app.tagline' | t }}</mat-card-subtitle>
        </mat-card-header>
        <mat-card-content>
          <form [formGroup]="form" (ngSubmit)="submit()">
            <mat-form-field appearance="outline">
              <mat-label>{{ 'auth.email' | t }}</mat-label>
              <input matInput type="email" formControlName="email" autocomplete="username" />
              @if (form.controls.email.hasError('required')) { <mat-error>{{ 'auth.required' | t }}</mat-error> }
              @if (form.controls.email.hasError('email')) { <mat-error>{{ 'auth.invalidEmail' | t }}</mat-error> }
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>{{ 'auth.password' | t }}</mat-label>
              <input matInput type="password" formControlName="password" autocomplete="current-password" />
              @if (form.controls.password.hasError('required')) { <mat-error>{{ 'auth.required' | t }}</mat-error> }
            </mat-form-field>
            @if (error()) { <p class="error">{{ error() }}</p> }
            <button mat-raised-button color="primary" type="submit" [disabled]="form.invalid || busy()">
              @if (busy()) { <mat-spinner diameter="18"></mat-spinner> } {{ 'auth.loginButton' | t }}
            </button>
          </form>
          <div class="row">
            <button mat-button (click)="switchLang()">{{ otherLangLabel() }}</button>
            <button mat-button (click)="theme.toggle()">{{ theme.theme() === 'dark' ? ('common.light' | t) : ('common.dark' | t) }}</button>
          </div>
        </mat-card-content>
      </mat-card>
    </div>
  `,
  styles: [`.login-wrap{display:flex;justify-content:center;padding:48px 16px}mat-card{width:100%;max-width:420px}form{display:flex;flex-direction:column;gap:8px;margin-top:16px}.error{color:#c62828}.row{display:flex;justify-content:space-between;margin-top:8px}button[type=submit]{display:flex;gap:8px;justify-content:center}`],
})
export class LoginComponent {
  private readonly fb = inject(FormBuilder);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslateService);
  private readonly signalr = inject(SignalRService);
  readonly theme = inject(ThemeService);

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
        // Language: per-user override (JWT user_lang) wins, else org default (org_lang).
        const lang = this.auth.userLanguage ?? this.auth.orgLanguage;
        void this.i18n.setLang(lang).then(() => {
          this.busy.set(false);
          void this.signalr.start();
          void this.router.navigate(['/dashboard']);
        });
      },
      error: (err: unknown) => {
        this.busy.set(false);
        this.error.set(err instanceof ApiError && err.status === 401 ? this.i18n.t('auth.loginFailed') : this.i18n.t('errors.networkError'));
      },
    });
  }
}
