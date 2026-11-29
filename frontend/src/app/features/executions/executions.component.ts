import { Component, OnDestroy, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { FormBuilder, ReactiveFormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { Subscription } from 'rxjs';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { TranslateService } from '../../core/i18n/translate.service';
import { AuthService } from '../../core/auth/auth.service';
import { ExecutionsService } from './executions.service';
import { SignalRService } from '../../core/signalr/signalr.service';
import { LoadingComponent, EmptyStateComponent, errorKey } from '../../shared/components/shared-ui';
import { Execution } from '../../core/http/models';

/**
 * Execution list (filters, §9.4) + detail with live steps via SignalR.
 * Pause/resume/cancel/retry buttons; the contract's 409 rules are shown
 * honestly (e.g. pause on waiting_approval is refused by the API — the UI
 * explains it instead of pretending it works).
 */
@Component({
  selector: 'app-executions',
  standalone: true,
  imports: [RouterLink, ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatSnackBarModule, TranslatePipe, LoadingComponent, EmptyStateComponent],
  template: `
    <h1>{{ 'executions.title' | t }}</h1>
    @if (loading()) { <app-loading /> }
    @if (error()) { <p class="error">{{ error() | t }}</p> }
    @if (!loading() && !error()) {
      @if (selected()) {
        <button mat-button (click)="backToList()">{{ 'common.back' | t }}</button>
        <mat-card>
          <mat-card-header>
            <mat-card-title>{{ selected()?.workflowName ?? selected()?.id }}</mat-card-title>
            <mat-card-subtitle>{{ selected()?.status }} · {{ 'executions.currentAgent' | t }}: {{ selected()?.currentAgentType ?? ('common.none' | t) }}</mat-card-subtitle>
          </mat-card-header>
          <mat-card-content>
            <p class="live">{{ signalr.connected() ? ('executions.liveUpdates' | t) : ('executions.liveUpdatesOff' | t) }}</p>
            <p><strong>{{ 'executions.startedAt' | t }}:</strong> {{ selected()?.startedAt ?? selected()?.createdAt }} · <strong>{{ 'executions.completedAt' | t }}:</strong> {{ selected()?.completedAt ?? '—' }}</p>
            <p><strong>{{ 'executions.tokenUsage' | t }}:</strong> {{ selected()?.tokenUsage?.promptTokens }} / {{ selected()?.tokenUsage?.completionTokens }} / {{ selected()?.tokenUsage?.totalTokens }} · <strong>{{ 'executions.costEstimate' | t }}:</strong> {{ selected()?.costEstimate?.amount }} {{ selected()?.costEstimate?.currency }} ({{ selected()?.costEstimate?.basis }})</p>
            @if (selected()?.error) {
              <p class="error"><strong>{{ 'executions.errorDetails' | t }}:</strong> {{ selected()?.error?.code }} — {{ selected()?.error?.message }}</p>
            }
            <h3>{{ 'executions.steps' | t }}</h3>
            @for (s of selected()?.steps ?? []; track s.stepId) {
              <p><strong>{{ s.name ?? s.stepId }}</strong> — {{ s.status }} · {{ 'executions.attempt' | t }} {{ s.attempt }} · {{ s.tokenUsage?.totalTokens ?? 0 }} tokens
              @if (s.error) { <br /><span class="error">{{ s.error.code }} — {{ s.error.message }}</span> }</p>
            }
            @if (selected()?.output) {
              <h3>{{ 'executions.output' | t }}</h3>
              <pre>{{ outputText() }}</pre>
            }
            <div class="actions">
              <button mat-raised-button (click)="pause()" [disabled]="selected()?.status !== 'running'">{{ 'executions.pause' | t }}</button>
              <button mat-raised-button (click)="resume()" [disabled]="selected()?.status !== 'paused'">{{ 'executions.resume' | t }}</button>
              <button mat-raised-button color="warn" (click)="cancel()" [disabled]="isTerminal()">{{ 'executions.cancel' | t }}</button>
              <button mat-raised-button (click)="retry()" [disabled]="selected()?.status !== 'failed'">{{ 'executions.retry' | t }}</button>
            </div>
            @if (selected()?.status === 'waiting_approval') { <p class="muted">{{ 'executions.pauseNotAllowed' | t }}</p> }
            @if (selected()?.status === 'paused') { <p class="muted">{{ 'executions.retryNote' | t }}</p> }
          </mat-card-content>
        </mat-card>
      } @else {
        <form [formGroup]="filterForm" (ngSubmit)="load()" class="inline-form">
          <mat-form-field appearance="outline">
            <mat-label>{{ 'executions.filterStatus' | t }}</mat-label>
            <mat-select formControlName="status">
              <mat-option value="">{{ 'common.all' | t }}</mat-option>
              @for (s of statuses; track s) { <mat-option [value]="s">{{ 'executions.' + s | t }}</mat-option> }
            </mat-select>
          </mat-form-field>
          <button mat-raised-button color="primary" type="submit">{{ 'common.refresh' | t }}</button>
        </form>
        @if (executions().length === 0) { <app-empty-state messageKey="executions.noExecutions" /> }
        @for (e of executions(); track e.id) {
          <mat-card class="row-card">
            <mat-card-content>
              <div><a [routerLink]="['/executions', e.id]">{{ e.workflowName ?? e.id }}</a><br /><span class="muted">{{ e.createdAt }}</span></div>
              <span class="status">{{ e.status }}</span>
              <span>{{ e.tokenUsage?.totalTokens ?? 0 }} tokens</span>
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
  styles: [`.row-card{margin:8px 0}.row-card mat-card-content{display:flex;gap:16px;align-items:center;flex-wrap:wrap}.muted{color:var(--nexus-muted);font-size:13px}.status{font-weight:600}.error{color:#c62828}.live{font-size:13px;color:var(--nexus-muted)}.actions{display:flex;gap:8px;flex-wrap:wrap;margin-top:16px}.inline-form{display:flex;gap:12px;align-items:flex-start;margin-bottom:8px}.pager{display:flex;gap:12px;align-items:center;margin-top:12px}pre{white-space:pre-wrap;word-break:break-word;background:var(--nexus-surface);padding:12px;border-radius:8px;font-size:12px}`],
})
export class ExecutionsComponent implements OnDestroy {
  readonly signalr = inject(SignalRService);
  private readonly auth = inject(AuthService);
  private readonly execSvc = inject(ExecutionsService);
  private readonly fb = inject(FormBuilder);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(TranslateService);
  private readonly route = inject(ActivatedRoute);

  readonly executions = signal<Execution[]>([]);
  readonly selected = signal<Execution | null>(null);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly page = signal(1);
  readonly totalPages = signal(1);
  readonly statuses = ['queued', 'running', 'paused', 'waiting_approval', 'completed', 'failed', 'cancelled', 'timed_out'];

  readonly filterForm = this.fb.group({ status: [''] });
  private subs: Subscription[] = [];

  constructor() {
    const id = this.route.snapshot.paramMap.get('id');
    if (id) this.loadOne(id);
    else this.load();
    this.subs.push(
      this.signalr.statusChanged$.subscribe((ev) => {
        const sel = this.selected();
        if (sel && ev.executionId === sel.id) this.refreshSelected();
        else this.load();
      }),
      this.signalr.stepCompleted$.subscribe(() => this.refreshSelected()),
      this.signalr.stepFailed$.subscribe(() => this.refreshSelected()),
      this.signalr.executionCompleted$.subscribe(() => this.refreshSelected()),
      this.signalr.executionFailed$.subscribe(() => this.refreshSelected()),
    );
  }

  ngOnDestroy(): void {
    const sel = this.selected();
    if (sel) void this.signalr.leaveExecution(sel.id);
    this.subs.forEach((s) => s.unsubscribe());
  }

  isTerminal(): boolean {
    return ['completed', 'failed', 'cancelled', 'timed_out'].includes(this.selected()?.status ?? '');
  }

  hasNext(): boolean {
    return this.page() < this.totalPages();
  }

  outputText(): string {
    try {
      return JSON.stringify(this.selected()?.output, null, 2);
    } catch {
      return String(this.selected()?.output ?? '');
    }
  }

  load(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    const status = this.filterForm.value.status;
    this.execSvc.list(orgId, { page: this.page(), pageSize: 20, sort: 'createdAt:desc', filter: status ? `status:${status}` : undefined }).subscribe({
      next: (p) => { this.executions.set(p.items); this.totalPages.set(p.totalPages); this.loading.set(false); },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }

  loadOne(id: string): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    this.execSvc.get(orgId, id).subscribe({
      next: (e) => {
        this.selected.set(e);
        this.loading.set(false);
        void this.signalr.joinExecution(e.id);
      },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }

  refreshSelected(): void {
    const orgId = this.auth.organizationId();
    const sel = this.selected();
    if (!orgId || !sel) return;
    this.execSvc.get(orgId, sel.id).subscribe({ next: (e) => this.selected.set(e) });
  }

  backToList(): void {
    const sel = this.selected();
    if (sel) void this.signalr.leaveExecution(sel.id);
    this.selected.set(null);
    this.load();
  }

  prevPage(): void { if (this.page() > 1) { this.page.update((p) => p - 1); this.load(); } }
  nextPage(): void { if (this.hasNext()) { this.page.update((p) => p + 1); this.load(); } }

  pause(): void { this.act('pause'); }
  resume(): void { this.act('resume'); }
  retry(): void { this.act('retry'); }

  cancel(): void {
    const reason = window.prompt(this.i18n.t('executions.cancelReason') ?? 'Reason');
    if (reason === null) return;
    this.act('cancel', reason);
  }

  private act(action: 'pause' | 'resume' | 'cancel' | 'retry', reason?: string): void {
    const orgId = this.auth.organizationId();
    const sel = this.selected();
    if (!orgId || !sel) return;
    const call = {
      pause: () => this.execSvc.pause(orgId, sel.id),
      resume: () => this.execSvc.resume(orgId, sel.id),
      cancel: () => this.execSvc.cancel(orgId, sel.id, reason),
      retry: () => this.execSvc.retry(orgId, sel.id),
    }[action]();
    const msgKey = { pause: 'executions.pausedMsg', resume: 'executions.resumedMsg', cancel: 'executions.cancelledMsg', retry: 'executions.retryStarted' }[action];
    call.subscribe({
      next: (e) => { this.selected.set(e); this.snack.open(this.i18n.t(msgKey), undefined, { duration: 3000 }); },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }
}
