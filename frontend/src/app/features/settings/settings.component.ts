import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { TranslateService } from '../../core/i18n/translate.service';
import { AuthService } from '../../core/auth/auth.service';
import { OrganizationsService } from '../organizations/organizations.service';
import { ThemeService } from '../../core/theme/theme.service';
import { errorKey } from '../../shared/components/shared-ui';

/** Profile / language (per-user override) / theme / change password (contract §4.5). */
@Component({
  selector: 'app-settings',
  standalone: true,
  imports: [ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatSnackBarModule, TranslatePipe],
  template: `
    <h1>{{ 'settings.title' | t }}</h1>
    <mat-card>
      <mat-card-header><mat-card-title>{{ 'settings.profile' | t }}</mat-card-title></mat-card-header>
      <mat-card-content>
        <p><strong>{{ 'settings.fullName' | t }}:</strong> {{ auth.user()?.fullName }}</p>
        <p><strong>{{ 'settings.email' | t }}:</strong> {{ auth.user()?.email }}</p>
        <p><strong>{{ 'settings.role' | t }}:</strong> {{ auth.user()?.role }}</p>
        <form [formGroup]="profileForm" (ngSubmit)="saveProfile()" class="col">
          <mat-form-field appearance="outline">
            <mat-label>{{ 'settings.fullName' | t }}</mat-label>
            <input matInput formControlName="fullName" />
          </mat-form-field>
          <button mat-raised-button color="primary" type="submit">{{ 'common.save' | t }}</button>
        </form>
      </mat-card-content>
    </mat-card>
    <mat-card>
      <mat-card-header><mat-card-title>{{ 'settings.language' | t }} / {{ 'settings.theme' | t }}</mat-card-title></mat-card-header>
      <mat-card-content class="col">
        <mat-form-field appearance="outline">
          <mat-label>{{ 'settings.language' | t }}</mat-label>
          <mat-select [value]="i18n.currentLang" (selectionChange)="changeLang($event.value)">
            <mat-option value="ar">{{ 'common.arabic' | t }}</mat-option>
            <mat-option value="en">{{ 'common.english' | t }}</mat-option>
          </mat-select>
        </mat-form-field>
        <mat-form-field appearance="outline">
          <mat-label>{{ 'settings.theme' | t }}</mat-label>
          <mat-select [value]="theme.theme()" (selectionChange)="theme.set($event.value)">
            <mat-option value="light">{{ 'common.light' | t }}</mat-option>
            <mat-option value="dark">{{ 'common.dark' | t }}</mat-option>
          </mat-select>
        </mat-form-field>
      </mat-card-content>
    </mat-card>
    <mat-card>
      <mat-card-header><mat-card-title>{{ 'settings.changePassword' | t }}</mat-card-title></mat-card-header>
      <mat-card-content>
        <form [formGroup]="pwForm" (ngSubmit)="changePassword()" class="col">
          <mat-form-field appearance="outline">
            <mat-label>{{ 'auth.currentPassword' | t }}</mat-label>
            <input matInput type="password" formControlName="currentPassword" />
          </mat-form-field>
          <mat-form-field appearance="outline">
            <mat-label>{{ 'auth.newPassword' | t }}</mat-label>
            <input matInput type="password" formControlName="newPassword" />
          </mat-form-field>
          @if (pwError()) { <p class="error">{{ pwError() }}</p> }
          <button mat-raised-button color="primary" type="submit" [disabled]="pwForm.invalid">{{ 'common.save' | t }}</button>
        </form>
      </mat-card-content>
    </mat-card>
  `,
  styles: [`.col{display:flex;flex-direction:column;gap:8px}mat-card{margin-bottom:16px}.error{color:#c62828}`],
})
export class SettingsComponent {
  readonly auth = inject(AuthService);
  readonly i18n = inject(TranslateService);
  readonly theme = inject(ThemeService);
  private readonly orgs = inject(OrganizationsService);
  private readonly fb = inject(FormBuilder);
  private readonly snack = inject(MatSnackBar);

  readonly pwError = signal('');

  readonly profileForm = this.fb.group({ fullName: [this.auth.user()?.fullName ?? '', Validators.required] });
  readonly pwForm = this.fb.group({
    currentPassword: ['', Validators.required],
    newPassword: ['', [Validators.required, Validators.minLength(8)]],
  });

  changeLang(lang: 'ar' | 'en'): void {
    void this.i18n.setLang(lang);
    // Persist the per-user override server-side too (contract §5.9).
    const orgId = this.auth.organizationId();
    const user = this.auth.user();
    if (orgId && user) {
      this.orgs.updateUser(orgId, user.id, { language: lang }).subscribe({
        next: (u) => this.auth.me().subscribe(),
        error: () => undefined,
      });
    }
  }

  saveProfile(): void {
    const orgId = this.auth.organizationId();
    const user = this.auth.user();
    if (!orgId || !user || this.profileForm.invalid) return;
    this.orgs.updateUser(orgId, user.id, { fullName: this.profileForm.value.fullName ?? '' }).subscribe({
      next: () => { this.auth.me().subscribe(); this.snack.open(this.i18n.t('settings.saved'), undefined, { duration: 3000 }); },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }

  changePassword(): void {
    if (this.pwForm.invalid) return;
    const v = this.pwForm.value;
    this.auth.changePassword(v.currentPassword ?? '', v.newPassword ?? '').subscribe({
      next: () => { this.pwError.set(''); this.pwForm.reset(); this.snack.open(this.i18n.t('auth.passwordChanged'), undefined, { duration: 3000 }); },
      error: (err: unknown) => this.pwError.set(this.i18n.t(errorKey(err))),
    });
  }
}
