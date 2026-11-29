import { Component, OnDestroy, inject, signal } from '@angular/core';
import { IonButton, IonCard, IonCardContent, IonCardHeader, IonCardTitle, IonContent, IonHeader, IonSpinner, IonTitle, IonToolbar } from '@ionic/angular/standalone';
import { Subscription } from 'rxjs';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { TranslateService } from '../../core/i18n/translate.service';
import { AuthService } from '../../core/auth/auth.service';
import { ExecutionsService } from './executions.service';
import { SignalRService } from '../../core/signalr/signalr.service';
import { Execution } from '../../core/http/models';

/** Mobile execution status view — list + detail with live steps via SignalR (§9). */
@Component({
  selector: 'app-executions',
  standalone: true,
  imports: [IonButton, IonCard, IonCardContent, IonCardHeader, IonCardTitle, IonContent, IonHeader, IonSpinner, IonTitle, IonToolbar, TranslatePipe],
  template: `
    <ion-header><ion-toolbar><ion-title>{{ 'executions.title' | t }}</ion-title></ion-toolbar></ion-header>
    <ion-content class="ion-padding">
      @if (loading()) { <ion-spinner></ion-spinner> }
      @if (error()) { <p class="error">{{ error() }}</p> }
      @if (selected()) {
        <ion-button fill="clear" (click)="backToList()">{{ 'common.back' | t }}</ion-button>
        <ion-card>
          <ion-card-header><ion-card-title>{{ selected()?.workflowName ?? selected()?.id }}</ion-card-title></ion-card-header>
          <ion-card-content>
            <p>{{ selected()?.status }} · {{ 'executions.currentAgent' | t }}: {{ selected()?.currentAgentType ?? ('common.none' | t) }}</p>
            <p>{{ 'executions.tokenUsage' | t }}: {{ selected()?.tokenUsage?.totalTokens }} · {{ 'executions.costEstimate' | t }}: {{ selected()?.costEstimate?.amount }} {{ selected()?.costEstimate?.currency }}</p>
            @if (selected()?.error) { <p class="error">{{ selected()?.error?.code }} — {{ selected()?.error?.message }}</p> }
            <p><strong>{{ 'executions.steps' | t }}:</strong></p>
            @for (s of selected()?.steps ?? []; track s.stepId) {
              <p><strong>{{ s.name ?? s.stepId }}</strong> — {{ s.status }} · {{ s.tokenUsage?.totalTokens ?? 0 }} tokens
              @if (s.error) { <br /><span class="error">{{ s.error.code }} — {{ s.error.message }}</span> }</p>
            }
          </ion-card-content>
        </ion-card>
      } @else {
        @if (executions().length === 0) { <p class="muted">{{ 'executions.noExecutions' | t }}</p> }
        @for (e of executions(); track e.id) {
          <ion-card (click)="select(e)">
            <ion-card-content>
              <p><strong>{{ e.workflowName ?? e.id }}</strong></p>
              <p class="muted">{{ e.status }} · {{ e.tokenUsage?.totalTokens ?? 0 }} tokens · {{ e.createdAt }}</p>
            </ion-card-content>
          </ion-card>
        }
      }
    </ion-content>
  `,
})
export class ExecutionsPage implements OnDestroy {
  readonly signalr = inject(SignalRService);
  private readonly auth = inject(AuthService);
  private readonly execSvc = inject(ExecutionsService);

  readonly executions = signal<Execution[]>([]);
  readonly selected = signal<Execution | null>(null);
  readonly loading = signal(true);
  readonly error = signal('');
  private subs: Subscription[] = [];

  constructor() {
    this.load();
    this.subs.push(
      this.signalr.statusChanged$.subscribe((ev) => {
        const sel = this.selected();
        if (sel && ev.executionId === sel.id) this.refreshSelected();
        else this.load();
      }),
      this.signalr.executionCompleted$.subscribe(() => this.refreshSelected()),
      this.signalr.executionFailed$.subscribe(() => this.refreshSelected()),
    );
  }

  ngOnDestroy(): void {
    const sel = this.selected();
    if (sel) void this.signalr.leaveExecution(sel.id);
    this.subs.forEach((s) => s.unsubscribe());
  }

  load(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); return; }
    this.execSvc.list(orgId, { page: 1, pageSize: 20, sort: 'createdAt:desc' }).subscribe({
      next: (p) => { this.executions.set(p.items); this.loading.set(false); },
      error: () => { this.loading.set(false); this.error.set('errors.networkError'); },
    });
  }

  select(e: Execution): void {
    this.selected.set(e);
    void this.signalr.joinExecution(e.id);
    this.refreshSelected();
  }

  backToList(): void {
    const sel = this.selected();
    if (sel) void this.signalr.leaveExecution(sel.id);
    this.selected.set(null);
    this.load();
  }

  refreshSelected(): void {
    const orgId = this.auth.organizationId();
    const sel = this.selected();
    if (!orgId || !sel) return;
    this.execSvc.get(orgId, sel.id).subscribe({ next: (e) => this.selected.set(e) });
  }
}
