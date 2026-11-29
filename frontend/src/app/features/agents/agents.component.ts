import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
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
import { AgentsService } from './agents.service';
import { LoadingComponent, EmptyStateComponent, errorKey } from '../../shared/components/shared-ui';
import { Agent, Execution } from '../../core/http/models';

/** Agent list (contract §6.2) + detail with configure + execution history (§6.8). */
@Component({
  selector: 'app-agents',
  standalone: true,
  imports: [RouterLink, ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatSnackBarModule, TranslatePipe, LoadingComponent, EmptyStateComponent],
  template: `
    <h1>{{ 'agents.title' | t }}</h1>
    @if (loading()) { <app-loading /> }
    @if (error()) { <p class="error">{{ error() | t }}</p> }
    @if (!loading() && !error()) {
      @if (selected()) {
        <button mat-button (click)="selected.set(null)">{{ 'common.back' | t }}</button>
        <mat-card>
          <mat-card-header><mat-card-title>{{ selected()?.name }}</mat-card-title>
          <mat-card-subtitle>{{ selected()?.agentType }} · {{ selected()?.status }}</mat-card-subtitle></mat-card-header>
          <mat-card-content>
            <p>{{ selected()?.description }}</p>
            <p><strong>{{ 'agents.model' | t }}:</strong> {{ selected()?.llm?.model }} ({{ selected()?.llm?.provider }}, {{ 'agents.temperature' | t }} {{ selected()?.llm?.temperature }})</p>
            <p><strong>{{ 'agents.tokenBudget' | t }}:</strong> {{ selected()?.limits?.tokenBudget }} · <strong>{{ 'agents.timeout' | t }}:</strong> {{ selected()?.limits?.timeoutSeconds }} · <strong>{{ 'agents.maxRetries' | t }}:</strong> {{ selected()?.limits?.maxRetries }}</p>
            <p><strong>{{ 'agents.tools' | t }}:</strong> {{ toolList() }}</p>
            @if (canConfigure()) {
              <form [formGroup]="configForm" (ngSubmit)="saveConfig()" class="inline-form">
                <mat-form-field appearance="outline">
                  <mat-label>{{ 'agents.status' | t }}</mat-label>
                  <mat-select formControlName="status">
                    <mat-option value="active">{{ 'agents.active' | t }}</mat-option>
                    <mat-option value="paused">{{ 'agents.paused' | t }}</mat-option>
                    <mat-option value="disabled">{{ 'agents.disabled' | t }}</mat-option>
                    <mat-option value="draft">{{ 'agents.draft' | t }}</mat-option>
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>{{ 'agents.model' | t }}</mat-label>
                  <input matInput formControlName="model" />
                </mat-form-field>
                <button mat-raised-button color="primary" type="submit">{{ 'common.save' | t }}</button>
              </form>
            }
            <h3>{{ 'agents.executionHistory' | t }}</h3>
            @if (history().length === 0) { <app-empty-state messageKey="executions.noExecutions" /> }
            @for (e of history(); track e.id) {
              <p><a [routerLink]="['/executions', e.id]">{{ e.workflowName ?? e.id }}</a> — {{ e.status }} · {{ e.tokenUsage?.totalTokens ?? 0 }} tokens</p>
            }
          </mat-card-content>
        </mat-card>
      } @else {
        @if (agents().length === 0) { <app-empty-state messageKey="agents.noAgents" /> }
        @for (a of agents(); track a.id) {
          <mat-card class="row-card">
            <mat-card-content>
              <div><strong>{{ a.name }}</strong><br /><span class="muted">{{ a.agentType }} · {{ a.llm.model }}</span></div>
              <span class="status">{{ a.status }}</span>
              <button mat-button (click)="select(a)">{{ 'common.view' | t }}</button>
            </mat-card-content>
          </mat-card>
        }
      }
    }
  `,
  styles: [`.row-card{margin:8px 0}.row-card mat-card-content{display:flex;gap:16px;align-items:center;flex-wrap:wrap}.muted{color:var(--nexus-muted);font-size:13px}.status{font-weight:600}.error{color:#c62828}.inline-form{display:flex;gap:12px;flex-wrap:wrap;align-items:flex-start;margin:12px 0}.inline-form mat-form-field{min-width:180px}`],
})
export class AgentsComponent {
  private readonly auth = inject(AuthService);
  private readonly agentsSvc = inject(AgentsService);
  private readonly fb = inject(FormBuilder);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(TranslateService);
  private readonly route = inject(ActivatedRoute);

  readonly agents = signal<Agent[]>([]);
  readonly selected = signal<Agent | null>(null);
  readonly history = signal<Execution[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');

  readonly configForm = this.fb.group({
    status: ['active', Validators.required],
    model: ['', Validators.required],
  });

  constructor() {
    const id = this.route.snapshot.paramMap.get('id');
    this.load(id ?? undefined);
  }

  canConfigure(): boolean {
    return this.auth.hasAnyPermission('agents.configure', 'agents.update');
  }

  toolList(): string {
    return (this.selected()?.tools ?? []).filter((t) => t.enabled).map((t) => t.tool).join(', ') || this.i18n.t('common.none');
  }

  load(preselectId?: string): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    this.agentsSvc.list(orgId, { page: 1, pageSize: 100, sort: 'createdAt:asc' }).subscribe({
      next: (p) => {
        this.agents.set(p.items);
        this.loading.set(false);
        if (preselectId) {
          const found = p.items.find((a) => a.id === preselectId);
          if (found) this.select(found);
        }
      },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }

  select(agent: Agent): void {
    this.selected.set(agent);
    this.configForm.patchValue({ status: agent.status, model: agent.llm.model });
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    this.agentsSvc.executions(orgId, agent.id, { page: 1, pageSize: 20 }).subscribe({
      next: (p) => this.history.set(p.items),
      error: () => this.history.set([]),
    });
  }

  saveConfig(): void {
    const orgId = this.auth.organizationId();
    const agent = this.selected();
    if (!orgId || !agent || this.configForm.invalid) return;
    const v = this.configForm.value;
    this.agentsSvc.patch(orgId, agent.id, { status: v.status, llm: { model: v.model } }).subscribe({
      next: (updated) => {
        this.selected.set(updated);
        this.agents.update((list) => list.map((a) => (a.id === updated.id ? updated : a)));
        this.snack.open(this.i18n.t('agents.agentSaved'), undefined, { duration: 3000 });
      },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }
}
