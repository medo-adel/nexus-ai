import { Component, OnDestroy, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { IonButton, IonCard, IonCardContent, IonCardHeader, IonCardTitle, IonContent, IonHeader, IonItem, IonLabel, IonSpinner, IonTextarea, IonTitle, IonToolbar } from '@ionic/angular/standalone';
import { Subscription } from 'rxjs';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { TranslateService } from '../../core/i18n/translate.service';
import { AuthService } from '../../core/auth/auth.service';
import { KnowledgeService } from './knowledge.service';
import { ExecutionsService } from '../executions/executions.service';
import { SignalRService } from '../../core/signalr/signalr.service';
import { KnowledgeAnswer } from '../../core/http/models';

/**
 * Mobile Knowledge Assistant Q&A — same contract as web (§10.5):
 * ask → 202 executionId → poll execution (+ SignalR execution.completed) →
 * answer with citations + report view.
 */
@Component({
  selector: 'app-qa',
  standalone: true,
  imports: [ReactiveFormsModule, IonButton, IonCard, IonCardContent, IonCardHeader, IonCardTitle, IonContent, IonHeader, IonItem, IonLabel, IonSpinner, IonTextarea, IonTitle, IonToolbar, TranslatePipe],
  template: `
    <ion-header><ion-toolbar><ion-title>{{ 'knowledge.ask' | t }}</ion-title></ion-toolbar></ion-header>
    <ion-content class="ion-padding">
      <form [formGroup]="form" (ngSubmit)="ask()">
        <ion-item>
          <ion-label position="stacked">{{ 'knowledge.question' | t }}</ion-label>
          <ion-textarea rows="3" formControlName="question"></ion-textarea>
        </ion-item>
        <ion-button expand="block" type="submit" [disabled]="form.invalid || asking()">{{ 'knowledge.askButton' | t }}</ion-button>
      </form>
      @if (asking()) { <p>{{ 'knowledge.asking' | t }}</p><ion-spinner></ion-spinner> }
      @if (askError()) { <p class="error">{{ askError() }}</p> }
      @if (answer()) {
        <ion-card>
          <ion-card-header><ion-card-title>{{ 'knowledge.reportTitle' | t }}</ion-card-title></ion-card-header>
          <ion-card-content>
            <p><strong>{{ 'knowledge.answer' | t }}:</strong></p>
            <p>{{ answer()?.answer }}</p>
            @if ((answer()?.citations?.length ?? 0) === 0) { <p class="muted">{{ 'knowledge.noAnswer' | t }}</p> }
            <p><strong>{{ 'knowledge.citations' | t }}:</strong></p>
            @for (c of answer()?.citations ?? []; track c.chunkId) {
              <p><strong>[{{ c.chunkId }}]</strong> {{ c.documentName }} (v{{ c.documentVersion }})@if (c.page) { · {{ 'knowledge.page' | t }} {{ c.page }} }<br /><span class="muted">{{ c.excerpt }}</span></p>
            }
            <p class="muted">{{ 'executions.tokenUsage' | t }}: {{ answer()?.tokenUsage?.totalTokens ?? 0 }}</p>
          </ion-card-content>
        </ion-card>
      }
    </ion-content>
  `,
})
export class QaPage implements OnDestroy {
  private readonly auth = inject(AuthService);
  private readonly knowledge = inject(KnowledgeService);
  private readonly executions = inject(ExecutionsService);
  private readonly signalr = inject(SignalRService);
  private readonly fb = inject(FormBuilder);
  private readonly i18n = inject(TranslateService);

  readonly form = this.fb.group({ question: ['', Validators.required] });
  readonly asking = signal(false);
  readonly askError = signal('');
  readonly answer = signal<KnowledgeAnswer | null>(null);

  private pollTimer?: ReturnType<typeof setInterval>;
  private subs: Subscription[] = [];
  private currentExecutionId: string | null = null;

  constructor() {
    this.subs.push(
      this.signalr.executionCompleted$.subscribe((p) => {
        const id = (p['executionId'] ?? p['executionid']) as string | undefined;
        if (id && id === this.currentExecutionId) this.fetchAnswer(id);
      }),
      this.signalr.executionFailed$.subscribe((p) => {
        const id = (p['executionId'] ?? p['executionid']) as string | undefined;
        if (id && id === this.currentExecutionId) {
          this.asking.set(false);
          this.askError.set(this.i18n.t('errors.serverError'));
        }
      }),
    );
  }

  ngOnDestroy(): void {
    this.subs.forEach((s) => s.unsubscribe());
    if (this.pollTimer) clearInterval(this.pollTimer);
  }

  ask(): void {
    const orgId = this.auth.organizationId();
    if (!orgId || this.form.invalid) return;
    const question = this.form.value.question ?? '';
    this.asking.set(true);
    this.askError.set('');
    this.answer.set(null);
    this.knowledge.ask(orgId, { question, language: this.i18n.currentLang, topK: 5 }).subscribe({
      next: (accepted) => {
        this.currentExecutionId = accepted.executionId;
        this.pollAnswer(accepted.executionId);
      },
      error: () => {
        this.asking.set(false);
        this.askError.set(this.i18n.t('errors.serverError'));
      },
    });
  }

  private pollAnswer(executionId: string): void {
    if (this.pollTimer) clearInterval(this.pollTimer);
    this.pollTimer = setInterval(() => this.fetchAnswer(executionId), 3000);
    this.fetchAnswer(executionId);
  }

  private fetchAnswer(executionId: string): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    this.executions.get(orgId, executionId).subscribe({
      next: (e) => {
        if (e.status === 'completed') {
          if (this.pollTimer) clearInterval(this.pollTimer);
          this.asking.set(false);
          const out = e.output as KnowledgeAnswer | null;
          if (out && typeof out.answer === 'string') this.answer.set({ ...out, executionId });
          else this.askError.set(this.i18n.t('knowledge.noAnswer'));
        } else if (e.status === 'failed' || e.status === 'cancelled' || e.status === 'timed_out') {
          if (this.pollTimer) clearInterval(this.pollTimer);
          this.asking.set(false);
          this.askError.set(e.error ? `${e.error.code} — ${e.error.message}` : this.i18n.t('errors.serverError'));
        }
      },
      error: () => {
        if (this.pollTimer) clearInterval(this.pollTimer);
        this.asking.set(false);
        this.askError.set(this.i18n.t('errors.networkError'));
      },
    });
  }
}
