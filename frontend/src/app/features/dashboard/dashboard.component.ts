import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { AuthService } from '../../core/auth/auth.service';
import { AgentsService } from '../agents/agents.service';
import { ExecutionsService } from '../executions/executions.service';
import { ApprovalsService } from '../approvals/approvals.service';
import { KnowledgeService } from '../knowledge/knowledge.service';
import { LoadingComponent, EmptyStateComponent, errorKey } from '../../shared/components/shared-ui';
import { forkJoin, of } from 'rxjs';
import { catchError } from 'rxjs/operators';
import { Execution } from '../../core/http/models';

/**
 * Dashboard — derived ONLY from existing endpoints (contract §§6, 9, 10, 13).
 * There is no /monitoring/overview endpoint in the backend (Phase 6 gap), so
 * the dashboard counts what the list endpoints return (first page, 100 rows).
 */
@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [RouterLink, MatButtonModule, MatCardModule, TranslatePipe, LoadingComponent, EmptyStateComponent],
  template: `
    <h1>{{ 'dashboard.title' | t }}</h1>
    <p class="note">{{ 'dashboard.overviewUnavailable' | t }}</p>
    @if (loading()) { <app-loading /> }
    @if (error()) { <p class="error">{{ error() }}</p> }
    @if (!loading() && !error()) {
      <div class="grid">
        <mat-card><mat-card-title>{{ 'dashboard.activeAgents' | t }}</mat-card-title><mat-card-content><strong>{{ activeAgents() }}</strong></mat-card-content></mat-card>
        <mat-card><mat-card-title>{{ 'dashboard.runningExecutions' | t }}</mat-card-title><mat-card-content><strong>{{ running() }}</strong></mat-card-content></mat-card>
        <mat-card><mat-card-title>{{ 'dashboard.pendingApprovals' | t }}</mat-card-title><mat-card-content><strong>{{ pendingApprovals() }}</strong></mat-card-content></mat-card>
        <mat-card><mat-card-title>{{ 'dashboard.totalTokens' | t }}</mat-card-title><mat-card-content><strong>{{ totalTokens() }}</strong></mat-card-content></mat-card>
        <mat-card><mat-card-title>{{ 'dashboard.completedExecutions' | t }}</mat-card-title><mat-card-content><strong>{{ completed() }}</strong></mat-card-content></mat-card>
        <mat-card><mat-card-title>{{ 'dashboard.documentsIndexed' | t }}</mat-card-title><mat-card-content><strong>{{ indexedDocs() }}</strong></mat-card-content></mat-card>
      </div>
      <h2>{{ 'dashboard.recentExecutions' | t }}</h2>
      @if (recent().length === 0) { <app-empty-state messageKey="executions.noExecutions" /> }
      @for (e of recent(); track e.id) {
        <mat-card class="row-card">
          <mat-card-content>
            <a [routerLink]="['/executions', e.id]">{{ e.workflowName ?? e.id }}</a>
            <span class="status">{{ e.status }}</span>
            <span>{{ e.tokenUsage?.totalTokens ?? 0 }} tokens</span>
          </mat-card-content>
        </mat-card>
      }
      <a mat-button routerLink="/executions">{{ 'dashboard.viewAll' | t }}</a>
    }
  `,
  styles: [`.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:12px;margin:16px 0}mat-card-content strong{font-size:28px}.note{color:var(--nexus-muted);font-size:13px}.row-card{margin:8px 0}.row-card mat-card-content{display:flex;gap:16px;align-items:center;flex-wrap:wrap}.status{font-weight:600}.error{color:#c62828}`],
})
export class DashboardComponent {
  private readonly auth = inject(AuthService);
  private readonly agents = inject(AgentsService);
  private readonly executions = inject(ExecutionsService);
  private readonly approvals = inject(ApprovalsService);
  private readonly knowledge = inject(KnowledgeService);

  readonly loading = signal(true);
  readonly error = signal('');
  readonly activeAgents = signal(0);
  readonly running = signal(0);
  readonly pendingApprovals = signal(0);
  readonly totalTokens = signal(0);
  readonly completed = signal(0);
  readonly indexedDocs = signal(0);
  readonly recent = signal<Execution[]>([]);

  constructor() {
    this.load();
  }

  load(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    forkJoin({
      agents: this.agents.list(orgId, { page: 1, pageSize: 100 }).pipe(catchError(() => of(null))),
      execs: this.executions.list(orgId, { page: 1, pageSize: 100, sort: 'createdAt:desc' }).pipe(catchError(() => of(null))),
      approvals: this.approvals.list(orgId, { page: 1, pageSize: 100, filter: 'status:pending' }).pipe(catchError(() => of(null))),
      docs: this.knowledge.listDocuments(orgId, { page: 1, pageSize: 100 }).pipe(catchError(() => of(null))),
    }).subscribe({
      next: (r) => {
        this.loading.set(false);
        this.activeAgents.set(r.agents?.items.filter((a) => a.status === 'active').length ?? 0);
        const execs = r.execs?.items ?? [];
        this.running.set(execs.filter((e) => e.status === 'running' || e.status === 'queued').length);
        this.completed.set(execs.filter((e) => e.status === 'completed').length);
        this.totalTokens.set(execs.reduce((s, e) => s + (e.tokenUsage?.totalTokens ?? 0), 0));
        this.recent.set(execs.slice(0, 5));
        this.pendingApprovals.set(r.approvals?.totalItems ?? 0);
        this.indexedDocs.set(r.docs?.items.filter((d) => d.status === 'indexed').length ?? 0);
      },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }
}
