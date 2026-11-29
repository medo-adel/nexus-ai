import { Component, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { ApiClient } from '../../core/http/api-client';
import { AuthService } from '../../core/auth/auth.service';
import { LoadingComponent, errorKey } from '../../shared/components/shared-ui';
import { MonitoringService } from './monitoring.service';
import { forkJoin, of } from 'rxjs';
import { catchError } from 'rxjs/operators';
import { LivenessHealth, MonitoringAuditLogEntry } from '../../core/http/models';

/**
 * Monitoring (contract §14).
 * Phase 8: the backend implements the §14 endpoints, so this screen reads
 * real organisation totals from /monitoring/overview, the real audit log
 * from /monitoring/audit-log, and authenticated health from
 * /monitoring/health (§14.5). It no longer derives first-page counts
 * from list endpoints. If the audit-log call fails (e.g. an older
 * backend), the audit card falls back to the "unavailable" notice
 * instead of inventing data. Billing (§15) still has no backend — the
 * pricing model is undecided — so this screen shows no billing data.
 */
@Component({
  selector: 'app-monitoring',
  standalone: true,
  imports: [MatButtonModule, MatCardModule, TranslatePipe, LoadingComponent],
  template: `
    <h1>{{ 'monitoring.title' | t }}</h1>
    @if (loading()) { <app-loading /> }
    @if (error()) { <p class="error">{{ error() | t }}</p> }
    @if (!loading() && !error()) {
      <mat-card>
        <mat-card-header><mat-card-title>{{ 'monitoring.apiHealth' | t }}</mat-card-title></mat-card-header>
        <mat-card-content>
          <p><strong>{{ 'monitoring.health' | t }}:</strong> {{ health()?.status ?? ('common.unknown' | t) }}</p>
          @for (c of checkEntries(); track c[0]) { <p>{{ c[0] }}: {{ c[1] }}</p> }
          <p class="muted">{{ 'monitoring.livenessNote' | t }}</p>
        </mat-card-content>
      </mat-card>
      <div class="grid">
        <mat-card><mat-card-title>{{ 'monitoring.executionsStats' | t }}</mat-card-title><mat-card-content>
          <p>{{ 'executions.completed' | t }}: {{ completed() }} · {{ 'executions.failed' | t }}: {{ failed() }} · {{ 'executions.running' | t }}: {{ running() }}</p>
          <p>{{ 'executions.totalTokens' | t }}: {{ totalTokens() }}</p>
        </mat-card-content></mat-card>
        <mat-card><mat-card-title>{{ 'monitoring.approvalsStats' | t }}</mat-card-title><mat-card-content>
          <p>{{ 'approvals.pending' | t }}: {{ pendingApprovals() }} · {{ 'approvals.approved' | t }}: {{ approved() }} · {{ 'approvals.expired' | t }}: {{ expiredApprovals() }}</p>
        </mat-card-content></mat-card>
        <mat-card><mat-card-title>{{ 'monitoring.knowledgeStats' | t }}</mat-card-title><mat-card-content>
          <p>{{ 'knowledge.indexed' | t }}: {{ indexedDocs() }} · {{ 'knowledge.failed' | t }}: {{ failedDocs() }} · {{ 'knowledge.documents' | t }}: {{ totalDocs() }}</p>
        </mat-card-content></mat-card>
      </div>
      @if (auditEntries() !== null) {
        <mat-card>
          <mat-card-header><mat-card-title>{{ 'monitoring.auditLog' | t }}</mat-card-title></mat-card-header>
          <mat-card-content>
            @if (auditEntries()!.length === 0) { <p class="muted">{{ 'monitoring.auditLogEmpty' | t }}</p> }
            @for (e of auditEntries()!; track e.id) {
              <p>{{ e.action }} · {{ e.actorType }} · {{ e.createdAt }}</p>
            }
          </mat-card-content>
        </mat-card>
      } @else {
        <mat-card class="warn-card">
          <mat-card-header><mat-card-title>{{ 'monitoring.auditUnavailable' | t }}</mat-card-title></mat-card-header>
          <mat-card-content><p>{{ 'monitoring.auditUnavailableDetail' | t }}</p></mat-card-content>
        </mat-card>
      }
    }
  `,
  styles: [`.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:12px;margin:16px 0}.muted{color:var(--nexus-muted);font-size:13px}.error{color:#c62828}.warn-card{border-inline-start:4px solid #ef6c00;margin-top:16px}`],
})
export class MonitoringComponent {
  private readonly api = inject(ApiClient);
  private readonly auth = inject(AuthService);
  private readonly monitoring = inject(MonitoringService);

  readonly loading = signal(true);
  readonly error = signal('');
  readonly health = signal<LivenessHealth | null>(null);
  readonly completed = signal(0);
  readonly failed = signal(0);
  readonly running = signal(0);
  readonly totalTokens = signal(0);
  readonly pendingApprovals = signal(0);
  readonly approved = signal(0);
  readonly expiredApprovals = signal(0);
  readonly indexedDocs = signal(0);
  readonly failedDocs = signal(0);
  readonly totalDocs = signal(0);
  /** null = the audit-log call failed (older backend); [] = loaded, empty. */
  readonly auditEntries = signal<MonitoringAuditLogEntry[] | null>(null);

  constructor() { this.load(); }

  checkEntries(): Array<[string, unknown]> {
    const checks = this.health()?.checks;
    return checks ? Object.entries(checks) : [];
  }

  load(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    forkJoin({
      health: this.monitoring.health(orgId).pipe(catchError(() => of(null))),
      overview: this.monitoring.overview(orgId).pipe(catchError(() => of(null))),
      audit: this.monitoring.auditLog(orgId, { page: 1, pageSize: 20 }).pipe(catchError(() => of(null))),
    }).subscribe({
      next: (r) => {
        this.loading.set(false);
        this.health.set((r.health as LivenessHealth | null) ?? null);
        const o = r.overview;
        if (o) {
          this.completed.set(o.executions.completed);
          this.failed.set(o.executions.failed);
          this.running.set(o.executions.running);
          this.totalTokens.set(o.tokenUsage.totalTokens);
          this.pendingApprovals.set(o.approvals.pending);
          this.approved.set(o.approvals.approved);
          this.expiredApprovals.set(o.approvals.expired);
          this.totalDocs.set(o.knowledge.documents);
          this.indexedDocs.set(o.knowledge.indexed);
          this.failedDocs.set(o.knowledge.failed);
        }
        this.auditEntries.set(r.audit ? r.audit.items : null);
      },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }
}
