import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatTabsModule } from '@angular/material/tabs';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { TranslateService } from '../../core/i18n/translate.service';
import { AuthService } from '../../core/auth/auth.service';
import { OrganizationsService } from './organizations.service';
import { LoadingComponent, EmptyStateComponent, errorKey } from '../../shared/components/shared-ui';
import { Organization, Role, User } from '../../core/http/models';

/** Org settings (incl. language), users list/invite/role assign, roles list (contract §5). */
@Component({
  selector: 'app-organizations',
  standalone: true,
  imports: [ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatSnackBarModule, MatTabsModule, TranslatePipe, LoadingComponent, EmptyStateComponent],
  template: `
    <h1>{{ 'org.title' | t }}</h1>
    @if (loading()) { <app-loading /> }
    @if (error()) { <p class="error">{{ error() | t }}</p> }
    @if (org()) {
      <mat-tab-group>
        <mat-tab [label]="'org.settings' | t">
          <form [formGroup]="settingsForm" (ngSubmit)="saveSettings()" class="tab-body">
            <mat-form-field appearance="outline">
              <mat-label>{{ 'org.name' | t }}</mat-label>
              <input matInput formControlName="name" />
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>{{ 'org.defaultLanguage' | t }}</mat-label>
              <mat-select formControlName="defaultLanguage">
                <mat-option value="ar">{{ 'common.arabic' | t }}</mat-option>
                <mat-option value="en">{{ 'common.english' | t }}</mat-option>
              </mat-select>
            </mat-form-field>
            <p class="muted">{{ 'org.settings' | t }}: {{ org()?.settings?.approvalApproverRole }} · {{ 'approvals.expiresIn' | t }} 24{{ 'approvals.hours' | t }} · {{ org()?.settings?.defaultAgentModel }}</p>
            <button mat-raised-button color="primary" type="submit" [disabled]="settingsForm.invalid">{{ 'common.save' | t }}</button>
          </form>
        </mat-tab>
        <mat-tab [label]="'org.users' | t">
          <div class="tab-body">
            <form [formGroup]="inviteForm" (ngSubmit)="invite()" class="inline-form">
              <mat-form-field appearance="outline">
                <mat-label>{{ 'auth.email' | t }}</mat-label>
                <input matInput type="email" formControlName="email" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>{{ 'org.fullName' | t }}</mat-label>
                <input matInput formControlName="fullName" />
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>{{ 'org.role' | t }}</mat-label>
                <mat-select formControlName="role">
                  <mat-option value="Member">{{ 'org.member' | t }}</mat-option>
                  <mat-option value="Admin">{{ 'org.admin' | t }}</mat-option>
                  <mat-option value="Viewer">{{ 'org.viewer' | t }}</mat-option>
                </mat-select>
              </mat-form-field>
              <button mat-raised-button color="primary" type="submit" [disabled]="inviteForm.invalid">{{ 'org.invite' | t }}</button>
            </form>
            @if (users().length === 0) { <app-empty-state messageKey="common.empty" /> }
            @for (u of users(); track u.id) {
              <mat-card class="row-card">
                <mat-card-content>
                  <div><strong>{{ u.fullName }}</strong><br /><span class="muted">{{ u.email }}</span></div>
                  <mat-form-field appearance="outline" class="role-field">
                    <mat-label>{{ 'org.role' | t }}</mat-label>
                    <mat-select [value]="u.role" (selectionChange)="assignRole(u, $event.value)" [disabled]="!canManageUsers()">
                      <mat-option value="Owner">{{ 'org.owner' | t }}</mat-option>
                      <mat-option value="Admin">{{ 'org.admin' | t }}</mat-option>
                      <mat-option value="Member">{{ 'org.member' | t }}</mat-option>
                      <mat-option value="Viewer">{{ 'org.viewer' | t }}</mat-option>
                    </mat-select>
                  </mat-form-field>
                  @if (canManageUsers() && u.id !== auth.user()?.id) {
                    <button mat-button color="warn" (click)="removeUser(u)">{{ 'org.deleteUser' | t }}</button>
                  }
                </mat-card-content>
              </mat-card>
            }
          </div>
        </mat-tab>
        <mat-tab [label]="'org.roles' | t">
          <div class="tab-body">
            @for (r of roles(); track r.name) {
              <mat-card class="row-card">
                <mat-card-content>
                  <strong>{{ r.name }}</strong>
                  <p class="muted">{{ r.permissions.join(', ') }}</p>
                </mat-card-content>
              </mat-card>
            }
          </div>
        </mat-tab>
      </mat-tab-group>
    }
  `,
  styles: [`.tab-body{padding:16px 4px;display:flex;flex-direction:column;gap:12px}.inline-form{display:flex;gap:12px;flex-wrap:wrap;align-items:flex-start}.inline-form mat-form-field{flex:1;min-width:180px}.row-card{margin:8px 0}.row-card mat-card-content{display:flex;gap:16px;align-items:center;flex-wrap:wrap}.role-field{width:160px}.muted{color:var(--nexus-muted);font-size:13px}.error{color:#c62828}`],
})
export class OrganizationsComponent {
  readonly auth = inject(AuthService);
  private readonly orgs = inject(OrganizationsService);
  private readonly fb = inject(FormBuilder);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(TranslateService);

  readonly org = signal<Organization | null>(null);
  readonly users = signal<User[]>([]);
  readonly roles = signal<Role[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');

  readonly settingsForm = this.fb.group({
    name: ['', Validators.required],
    defaultLanguage: ['ar', Validators.required],
  });
  readonly inviteForm = this.fb.group({
    email: ['', [Validators.required, Validators.email]],
    fullName: ['', Validators.required],
    role: ['Member', Validators.required],
  });

  constructor() {
    this.load();
  }

  canManageUsers(): boolean {
    return this.auth.hasAnyPermission('users.update', 'users.delete', 'roles.assign');
  }

  load(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    this.orgs.get(orgId).subscribe({
      next: (o) => {
        this.org.set(o);
        this.settingsForm.patchValue({ name: o.name, defaultLanguage: o.defaultLanguage });
        this.loading.set(false);
      },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
    this.orgs.listUsers(orgId, { page: 1, pageSize: 100 }).subscribe({ next: (p) => this.users.set(p.items) });
    this.orgs.listRoles(orgId).subscribe({ next: (r) => this.roles.set(r.roles) });
  }

  saveSettings(): void {
    const orgId = this.auth.organizationId();
    if (!orgId || this.settingsForm.invalid) return;
    const v = this.settingsForm.value;
    this.orgs.update(orgId, { name: v.name ?? '', defaultLanguage: v.defaultLanguage ?? 'ar' }).subscribe({
      next: (o) => {
        this.org.set(o);
        this.snack.open(this.i18n.t('org.settingsSaved'), undefined, { duration: 3000 });
        void this.i18n.setLang(o.defaultLanguage === 'en' ? 'en' : 'ar');
      },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }

  invite(): void {
    const orgId = this.auth.organizationId();
    if (!orgId || this.inviteForm.invalid) return;
    const v = this.inviteForm.value;
    this.orgs.invite(orgId, { email: v.email ?? '', fullName: v.fullName ?? '', role: v.role ?? 'Member', language: this.i18n.currentLang }).subscribe({
      next: () => {
        this.snack.open(this.i18n.t('org.userInvited'), undefined, { duration: 3000 });
        this.inviteForm.reset({ role: 'Member' });
      },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }

  assignRole(user: User, role: string): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    this.orgs.assignRole(orgId, user.id, role).subscribe({
      next: (u) => {
        this.users.update((list) => list.map((x) => (x.id === u.id ? u : x)));
        this.snack.open(this.i18n.t('org.roleUpdated'), undefined, { duration: 3000 });
      },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }

  removeUser(user: User): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    if (!window.confirm(this.i18n.t('org.confirmDeleteUser'))) return;
    this.orgs.deleteUser(orgId, user.id).subscribe({
      next: () => {
        this.users.update((list) => list.filter((x) => x.id !== user.id));
        this.snack.open(this.i18n.t('org.userRemoved'), undefined, { duration: 3000 });
      },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }
}
