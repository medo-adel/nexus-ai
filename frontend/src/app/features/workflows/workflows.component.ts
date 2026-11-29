import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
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
import { WorkflowsService } from './workflows.service';
import { ExecutionsService } from '../executions/executions.service';
import { LoadingComponent, EmptyStateComponent, errorKey } from '../../shared/components/shared-ui';
import { Execution, WorkflowDefinition } from '../../core/http/models';

/**
 * Workflow list/detail (contract §8) + execute (§9.3) + execution history.
 * Detail shows versions note: PUT creates a new version with a NEW id (Phase 6).
 * Full workflow authoring (step editor) is intentionally a simple JSON form:
 * definitions are authored as JSON matching contract §8.1 — no visual builder
 * is in scope for Phase 7.
 */
@Component({
  selector: 'app-workflows',
  standalone: true,
  imports: [RouterLink, ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatSnackBarModule, TranslatePipe, LoadingComponent, EmptyStateComponent],
  template: `
    <h1>{{ 'workflows.title' | t }}</h1>
    @if (loading()) { <app-loading /> }
    @if (error()) { <p class="error">{{ error() | t }}</p> }
    @if (!loading() && !error()) {
      @if (selected()) {
        <button mat-button (click)="backToList()">{{ 'common.back' | t }}</button>
        <mat-card>
          <mat-card-header>
            <mat-card-title>{{ selected()?.name }} (v{{ selected()?.version }})</mat-card-title>
            <mat-card-subtitle>{{ selected()?.mode }} · {{ selected()?.status }}</mat-card-subtitle>
          </mat-card-header>
          <mat-card-content>
            <p>{{ selected()?.description }}</p>
            <p class="muted">{{ 'workflows.newVersionNote' | t }}</p>
            <h3>{{ 'workflows.steps' | t }}</h3>
            @for (s of selected()?.steps ?? []; track s.id) {
              <p><strong>{{ s.name }}</strong> — {{ s.agentType }} · {{ 'workflows.dependsOn' | t }}: {{ s.dependsOn.join(', ') || ('common.none' | t) }}
              @if (s.requiresApproval) { <span class="flag">· {{ 'workflows.stepRequiresApproval' | t }}</span> }
              @if (s.requiresTwoApprovals) { <span class="flag">· {{ 'workflows.requiresTwoApprovals' | t }}</span> }</p>
            }
            @if (canExecute()) {
              <form [formGroup]="execForm" (ngSubmit)="execute()" class="exec-form">
                <mat-form-field appearance="outline">
                  <mat-label>{{ 'workflows.input' | t }}</mat-label>
                  <textarea matInput rows="3" formControlName="input"></textarea>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ 'workflows.priority' | t }}</mat-label>
                  <mat-select formControlName="priority">
                    <mat-option value="low">{{ 'workflows.low' | t }}</mat-option>
                    <mat-option value="normal">{{ 'workflows.normal' | t }}</mat-option>
                    <mat-option value="high">{{ 'workflows.high' | t }}</mat-option>
                  </mat-select>
                </mat-form-field>
                <button mat-raised-button color="primary" type="submit" [disabled]="execForm.invalid">{{ 'workflows.execute' | t }}</button>
              </form>
            }
            <h3>{{ 'executions.title' | t }}</h3>
            @if (history().length === 0) { <app-empty-state messageKey="executions.noExecutions" /> }
            @for (e of history(); track e.id) {
              <p><a [routerLink]="['/executions', e.id]">{{ e.id }}</a> — {{ e.status }} · {{ e.tokenUsage?.totalTokens ?? 0 }} tokens</p>
            }
          </mat-card-content>
        </mat-card>
      } @else {
        @if (workflows().length === 0) { <app-empty-state messageKey="workflows.noWorkflows" /> }
        @for (w of workflows(); track w.id) {
          <mat-card class="row-card">
            <mat-card-content>
              <div><strong>{{ w.name }}</strong> (v{{ w.version }})<br /><span class="muted">{{ w.mode }} · {{ w.steps.length }} {{ 'workflows.steps' | t }}</span></div>
              <span class="status">{{ w.status }}</span>
              <button mat-button (click)="select(w)">{{ 'common.view' | t }}</button>
            </mat-card-content>
          </mat-card>
        }
      }
    }
  `,
  styles: [`.row-card{margin:8px 0}.row-card mat-card-content{display:flex;gap:16px;align-items:center;flex-wrap:wrap}.muted{color:var(--nexus-muted);font-size:13px}.status{font-weight:600}.error{color:#c62828}.flag{color:#8d6e00}.exec-form{display:flex;flex-direction:column;gap:8px;margin:16px 0}.exec-form mat-form-field{width:100%}`],
})
export class WorkflowsComponent {
  private readonly auth = inject(AuthService);
  private readonly workflowsSvc = inject(WorkflowsService);
  private readonly executionsSvc = inject(ExecutionsService);
  private readonly fb = inject(FormBuilder);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(TranslateService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  readonly workflows = signal<WorkflowDefinition[]>([]);
  readonly selected = signal<WorkflowDefinition | null>(null);
  readonly history = signal<Execution[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');

  readonly execForm = this.fb.group({
    input: ['{}', Validators.required],
    priority: ['normal', Validators.required],
  });

  constructor() {
    const id = this.route.snapshot.paramMap.get('id');
    this.load(id ?? undefined);
  }

  canExecute(): boolean {
    return this.auth.hasPermission('workflows.execute') && this.selected()?.status === 'active';
  }

  load(preselectId?: string): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    this.workflowsSvc.list(orgId, { page: 1, pageSize: 100, sort: 'createdAt:desc' }).subscribe({
      next: (p) => {
        this.workflows.set(p.items);
        this.loading.set(false);
        if (preselectId) {
          const found = p.items.find((w) => w.id === preselectId);
          if (found) this.select(found);
        }
      },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }

  select(w: WorkflowDefinition): void {
    this.selected.set(w);
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    this.executionsSvc.list(orgId, { page: 1, pageSize: 20, filter: `workflowId:${w.id}` }).subscribe({
      next: (p) => this.history.set(p.items),
      error: () => this.history.set([]),
    });
  }

  backToList(): void {
    this.selected.set(null);
    void this.router.navigate(['/workflows']);
  }

  execute(): void {
    const orgId = this.auth.organizationId();
    const w = this.selected();
    if (!orgId || !w || this.execForm.invalid) return;
    let input: Record<string, unknown> = {};
    try {
      input = JSON.parse(this.execForm.value.input ?? '{}') as Record<string, unknown>;
    } catch {
      this.snack.open(this.i18n.t('errors.validationFailed'), undefined, { duration: 4000 });
      return;
    }
    this.workflowsSvc.execute(orgId, w.id, { input, priority: this.execForm.value.priority ?? 'normal' }).subscribe({
      next: (accepted) => {
        this.snack.open(this.i18n.t('workflows.executionStarted'), undefined, { duration: 3000 });
        void this.router.navigate(['/executions', accepted.id]);
      },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }
}
