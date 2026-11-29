import { Component, OnDestroy, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule } from '@angular/forms';
import { IonButton, IonCard, IonCardContent, IonCardHeader, IonCardTitle, IonContent, IonHeader, IonItem, IonLabel, IonSpinner, IonTextarea, IonTitle, IonToolbar } from '@ionic/angular/standalone';
import { Subscription } from 'rxjs';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { TranslateService } from '../../core/i18n/translate.service';
import { AuthService } from '../../core/auth/auth.service';
import { ApprovalsService } from './approvals.service';
import { SignalRService } from '../../core/signalr/signalr.service';
import { Approval } from '../../core/http/models';

/** Mobile approval inbox — same contract as web (§13), incl. 24h expiry + two-approver display. */
@Component({
  selector: 'app-approvals',
  standalone: true,
  imports: [ReactiveFormsModule, IonButton, IonCard, IonCardContent, IonCardHeader, IonCardTitle, IonContent, IonHeader, IonItem, IonLabel, IonSpinner, IonTextarea, IonTitle, IonToolbar, TranslatePipe],
  template: `
    <ion-header><ion-toolbar><ion-title>{{ 'approvals.inbox' | t }}</ion-title></ion-toolbar></ion-header>
    <ion-content class="ion-padding">
      @if (loading()) { <ion-spinner></ion-spinner> }
      @if (error()) { <p class="error">{{ error() }}</p> }
      @if (!loading() && approvals().length === 0) { <p class="muted">{{ 'approvals.noPending' | t }}</p> }
      @for (a of approvals(); track a.id) {
        <ion-card>
          <ion-card-header>
            <ion-card-title>{{ a.stepName ?? a.id }}</ion-card-title>
          </ion-card-header>
          <ion-card-content>
            <p>{{ a.payload?.summary }}</p>
            <p class="muted">{{ a.status }} · {{ 'approvals.expiresIn' | t }}: {{ countdown(a) }} · {{ a.approvalsReceived }}/{{ a.requiredApprovals }}</p>
            @if (a.requiredApprovals > 1 && a.status === 'pending') { <p class="muted">{{ 'approvals.twoApproverNote' | t }}</p> }
            @if (selectedId() === a.id && a.status === 'pending' && canDecide()) {
              <form [formGroup]="decideForm">
                <ion-item>
                  <ion-label position="stacked">{{ 'approvals.comment' | t }}</ion-label>
                  <ion-textarea rows="2" formControlName="comment"></ion-textarea>
                </ion-item>
                @if (decideError()) { <p class="error">{{ decideError() }}</p> }
                <ion-button (click)="decide(a, 'approve')">{{ 'approvals.approve' | t }}</ion-button>
                <ion-button color="danger" (click)="decide(a, 'reject')">{{ 'approvals.reject' | t }}</ion-button>
                <ion-button fill="outline" (click)="decide(a, 'request_modification')">{{ 'approvals.requestModification' | t }}</ion-button>
              </form>
            }
            @if (a.status === 'pending') {
              <ion-button fill="clear" (click)="selectedId.set(selectedId() === a.id ? null : a.id)">{{ 'common.view' | t }}</ion-button>
            }
            @if (a.decision) { <p><strong>{{ 'approvals.decision' | t }}:</strong> {{ a.decision }}</p> }
          </ion-card-content>
        </ion-card>
      }
    </ion-content>
  `,
})
export class ApprovalsPage implements OnDestroy {
  private readonly auth = inject(AuthService);
  private readonly approvalsSvc = inject(ApprovalsService);
  private readonly signalr = inject(SignalRService);
  private readonly fb = inject(FormBuilder);
  private readonly i18n = inject(TranslateService);

  readonly approvals = signal<Approval[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly decideError = signal('');
  readonly selectedId = signal<string | null>(null);
  readonly decideForm = this.fb.group({ comment: [''] });
  private subs: Subscription[] = [];
  private tick?: ReturnType<typeof setInterval>;
  private readonly now = signal(Date.now());

  constructor() {
    this.load();
    this.subs.push(
      this.signalr.approvalRequested$.subscribe(() => this.load()),
      this.signalr.approvalDecided$.subscribe(() => this.load()),
      this.signalr.approvalExpired$.subscribe(() => this.load()),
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

  countdown(a: Approval): string {
    const ms = new Date(a.expiresAt).getTime() - this.now();
    if (ms <= 0) return this.i18n.t('approvals.expired');
    const h = Math.floor(ms / 3600000);
    const m = Math.floor((ms % 3600000) / 60000);
    return `${h}${this.i18n.t('approvals.hours')} ${m}${this.i18n.t('approvals.minutes')}`;
  }

  load(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set(this.i18n.t('errors.unauthorized')); return; }
    this.approvalsSvc.list(orgId, { page: 1, pageSize: 20, sort: 'requestedAt:desc' }).subscribe({
      next: (p) => { this.approvals.set(p.items); this.loading.set(false); },
      error: () => { this.loading.set(false); this.error.set(this.i18n.t('errors.networkError')); },
    });
  }

  decide(a: Approval, decision: 'approve' | 'reject' | 'request_modification'): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    const comment = this.decideForm.value.comment?.trim() ?? '';
    if (decision !== 'approve' && !comment) {
      this.decideError.set(this.i18n.t('approvals.commentRequired'));
      return;
    }
    this.decideError.set('');
    this.approvalsSvc.decide(orgId, a.id, { decision, comment: comment || undefined }).subscribe({
      next: (updated) => {
        this.approvals.update((list) => list.map((x) => (x.id === updated.id ? updated : x)));
        this.selectedId.set(null);
      },
      error: () => this.decideError.set(this.i18n.t('errors.serverError')),
    });
  }
}
