import { Component, OnDestroy, inject, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { Subscription } from 'rxjs';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { TranslateService } from '../../core/i18n/translate.service';
import { AuthService } from '../../core/auth/auth.service';
import { ApprovalsService } from './approvals.service';
import { SignalRService } from '../../core/signalr/signalr.service';
import { LoadingComponent, EmptyStateComponent, errorKey } from '../../shared/components/shared-ui';
import { Approval, ApprovalAuditEntry } from '../../core/http/models';

/**
 * Approval inbox (contract §13): expiry countdown (24h), approve / reject /
 * request-modification, two-approver display (received vs required).
 * Live updates via ApprovalHub (approval.requested / approval.decided / expired).
 */
@Component({
  selector: 'app-approvals',
  standalone: true,
  imports: [ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatSnackBarModule, TranslatePipe, LoadingComponent, EmptyStateComponent],
  template: `
    <h1>{{ 'approvals.inbox' | t }}</h1>
    @if (loading()) { <app-loading /> }
    @if (error()) { <p class="error">{{ error() | t }}</p> }
    @if (!loading() && !error()) {
      @if (selected()) {
        <button mat-button (click)="backToList()">{{ 'common.back' | t }}</button>
        <mat-card>
          <mat-card-header>
            <mat-card-title>{{ selected()?.stepName ?? selected()?.id }}</mat-card-title>
            <mat-card-subtitle>{{ selected()?.status }} · {{ 'approvals.expiresAt' | t }}: {{ selected()?.expiresAt }}</mat-card-subtitle>
          </mat-card-header>
          <mat-card-content>
            <p><strong>{{ 'approvals.step' | t }}:</strong> {{ selected()?.stepId }} · {{ selected()?.agentType }}</p>
            <p><strong>{{ 'approvals.payload' | t }}:</strong> {{ selected()?.payload?.summary }}</p>
            @if (selected()?.payload?.details) { <pre>{{ detailsText() }}</pre> }
            <p><strong>{{ 'approvals.requiredApprovals' | t }}:</strong> {{ selected()?.requiredApprovals }} · <strong>{{ 'approvals.approvalsReceived' | t }}:</strong> {{ selected()?.approvalsReceived }}</p>
            @if ((selected()?.requiredApprovals ?? 1) > 1 && selected()?.status === 'pending') {
              <p class="warn">{{ 'approvals.twoApproverNote' | t }}</p>
            }
            @if (selected()?.decision) {
              <p><strong>{{ 'approvals.decision' | t }}:</strong> {{ selected()?.decision }} · {{ selected()?.comment }}</p>
            }
            @if (selected()?.status === 'pending' && canDecide()) {
              <form [formGroup]="decideForm" class="decide-form">
                <mat-form-field appearance="outline">
                  <mat-label>{{ 'approvals.comment' | t }}</mat-label>
                  <textarea matInput rows="2" formControlName="comment"></textarea>
                  <mat-hint>{{ 'approvals.commentRequired' | t }}</mat-hint>
                </mat-form-field>
                <div class="actions">
                  <button mat-raised-button color="primary" (click)="decide('approve')">{{ 'approvals.approve' | t }}</button>
                  <button mat-raised-button color="warn" (click)="decide('reject')">{{ 'approvals.reject' | t }}</button>
                  <button mat-raised-button (click)="decide('request_modification')">{{ 'approvals.requestModification' | t }}</button>
                </div>
                @if (decideError()) { <p class="error">{{ decideError() }}</p> }
              </form>
            }
            <h3>{{ 'approvals.audit' | t }}</h3>
            @for (a of audit(); track a.id) {
              <p>{{ a.createdAt }} — {{ a.action }} ({{ a.actorRole ?? a.actorId ?? 'system' }})@if (a.comment) { : {{ a.comment }} }</p>
            }
          </mat-card-content>
        </mat-card>
      } @else {
        @if (approvals().length === 0) { <app-empty-state messageKey="approvals.noPending" /> }
        @for (a of approvals(); track a.id) {
          <mat-card class="row-card">
            <mat-card-content>
              <div><strong>{{ a.stepName ?? a.id }}</strong><br /><span class="muted">{{ a.payload?.summary ?? '' }}</span></div>
              <span class="status">{{ a.status }}</span>
              <span class="muted">{{ 'approvals.expiresIn' | t }}: {{ countdown(a) }}</span>
              <span class="muted">{{ a.approvalsReceived }}/{{ a.requiredApprovals }}</span>
              <button mat-button (click)="select(a)">{{ 'common.view' | t }}</button>
            </mat-card-content>
          </mat-card>
        }
        <div class="pager">
          <button mat-button (click)="prevPage()" [disabled]="page() <= 1">{{ 'common.previous' | t }}</button>
          <span>{{ 'common.page' | t }} {{ page() }} {{ 'common.of' | t }} {{ totalPages() }}</span>
          <button mat-button (click)="nextPage()" [disabled]="!hasNext()">{{ 'common.next' | t }}</button>
        </div>
      }
    }
  `,
  styles: [`.row-card{margin:8px 0}.row-card mat-card-content{display:flex;gap:16px;align-items:center;flex-wrap:wrap}.muted{color:var(--nexus-muted);font-size:13px}.status{font-weight:600}.error{color:#c62828}.warn{color:#8d6e00}.decide-form{display:flex;flex-direction:column;gap:8px;margin-top:12px}.actions{display:flex;gap:8px;flex-wrap:wrap}.pager{display:flex;gap:12px;align-items:center;margin-top:12px}pre{white-space:pre-wrap;word-break:break-word;background:var(--nexus-surface);padding:12px;border-radius:8px;font-size:12px}`],
})
export class ApprovalsComponent implements OnDestroy {
  private readonly auth = inject(AuthService);
  private readonly approvalsSvc = inject(ApprovalsService);
  private readonly signalr = inject(SignalRService);
  private readonly fb = inject(FormBuilder);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(TranslateService);
  private readonly route = inject(ActivatedRoute);

  readonly approvals = signal<Approval[]>([]);
  readonly selected = signal<Approval | null>(null);
  readonly audit = signal<ApprovalAuditEntry[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly decideError = signal('');
  readonly page = signal(1);
  readonly totalPages = signal(1);
  private subs: Subscription[] = [];
  private tick?: ReturnType<typeof setInterval>;
  readonly now = signal(Date.now());

  readonly decideForm = this.fb.group({ comment: [''] });

  constructor() {
    const id = this.route.snapshot.paramMap.get('id');
    if (id) this.loadOne(id);
    else this.load();
    this.subs.push(
      this.signalr.approvalRequested$.subscribe(() => this.load()),
      this.signalr.approvalDecided$.subscribe(() => { this.load(); this.refreshSelected(); }),
      this.signalr.approvalExpired$.subscribe(() => { this.load(); this.refreshSelected(); }),
    );
    this.tick = setInterval(() => this.now.set(Date.now()), 30000);
  }

  ngOnDestroy(): void {
    this.subs.forEach((s) => s.unsubscribe());
    if (this.tick) clearInterval(this.tick);
  }

  canDecide(): boolean {
    return this.auth.hasPermission('approvals.decide');
  }

  hasNext(): boolean { return this.page() < this.totalPages(); }

  /** Live 24h expiry countdown (recomputed every 30s). */
  countdown(a: Approval): string {
    const ms = new Date(a.expiresAt).getTime() - this.now();
    if (ms <= 0) return this.i18n.t('approvals.expired');
    const h = Math.floor(ms / 3600000);
    const m = Math.floor((ms % 3600000) / 60000);
    return `${h}${this.i18n.t('approvals.hours')} ${m}${this.i18n.t('approvals.minutes')}`;
  }

  detailsText(): string {
    try { return JSON.stringify(this.selected()?.payload?.details, null, 2); } catch { return ''; }
  }

  load(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    this.approvalsSvc.list(orgId, { page: this.page(), pageSize: 20, sort: 'requestedAt:desc' }).subscribe({
      next: (p) => { this.approvals.set(p.items); this.totalPages.set(p.totalPages); this.loading.set(false); },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }

  loadOne(id: string): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    this.approvalsSvc.get(orgId, id).subscribe({
      next: (a) => { this.selected.set(a); this.loading.set(false); this.loadAudit(a); },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }

  refreshSelected(): void {
    const orgId = this.auth.organizationId();
    const sel = this.selected();
    if (!orgId || !sel) return;
    this.approvalsSvc.get(orgId, sel.id).subscribe({ next: (a) => { this.selected.set(a); this.loadAudit(a); } });
  }

  loadAudit(a: Approval): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    this.approvalsSvc.audit(orgId, a.id, { page: 1, pageSize: 50, sort: 'createdAt:asc' }).subscribe({
      next: (p) => this.audit.set(p.items),
      error: () => this.audit.set([]),
    });
  }

  select(a: Approval): void {
    this.selected.set(a);
    this.loadAudit(a);
  }

  backToList(): void {
    this.selected.set(null);
    this.load();
  }

  prevPage(): void { if (this.page() > 1) { this.page.update((p) => p - 1); this.load(); } }
  nextPage(): void { if (this.hasNext()) { this.page.update((p) => p + 1); this.load(); } }

  decide(decision: 'approve' | 'reject' | 'request_modification'): void {
    const orgId = this.auth.organizationId();
    const sel = this.selected();
    if (!orgId || !sel) return;
    const comment = this.decideForm.value.comment?.trim() ?? '';
    if (decision !== 'approve' && !comment) {
      this.decideError.set(this.i18n.t('approvals.commentRequired'));
      return;
    }
    this.decideError.set('');
    this.approvalsSvc.decide(orgId, sel.id, { decision, comment: comment || undefined }).subscribe({
      next: (a) => {
        this.selected.set(a);
        this.loadAudit(a);
        this.snack.open(this.i18n.t('approvals.decided'), undefined, { duration: 3000 });
      },
      error: (err: unknown) => this.decideError.set(this.i18n.t(errorKey(err))),
    });
  }
}
