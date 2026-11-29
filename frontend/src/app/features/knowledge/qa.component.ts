import { Component, OnDestroy, inject, signal } from '@angular/core';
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
import { KnowledgeService } from './knowledge.service';
import { ExecutionsService } from '../executions/executions.service';
import { SignalRService } from '../../core/signalr/signalr.service';
import { LoadingComponent, EmptyStateComponent, errorKey } from '../../shared/components/shared-ui';
import { Conversation, KnowledgeAnswer } from '../../core/http/models';

/**
 * Knowledge Assistant Q&A (contract §10.5): ask → 202 with executionId →
 * poll the execution (and listen for execution.completed on SignalR) →
 * answer + citations from the execution output → report view.
 * The answer object lives inside the completed execution's output.
 */
@Component({
  selector: 'app-knowledge-qa',
  standalone: true,
  imports: [ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatSnackBarModule, TranslatePipe, LoadingComponent, EmptyStateComponent],
  template: `
    <h1>{{ 'knowledge.ask' | t }}</h1>
    <form [formGroup]="form" (ngSubmit)="ask()" class="ask-form">
      <mat-form-field appearance="outline">
        <mat-label>{{ 'knowledge.question' | t }}</mat-label>
        <textarea matInput rows="3" formControlName="question"></textarea>
      </mat-form-field>
      <button mat-raised-button color="primary" type="submit" [disabled]="form.invalid || asking()">{{ 'knowledge.askButton' | t }}</button>
    </form>
    @if (asking()) { <p>{{ 'knowledge.asking' | t }}</p><app-loading /> }
    @if (askError()) { <p class="error">{{ askError() }}</p> }
    @if (answer()) {
      <mat-card>
        <mat-card-header><mat-card-title>{{ 'knowledge.reportTitle' | t }}</mat-card-title></mat-card-header>
        <mat-card-content>
          <p><strong>{{ 'knowledge.question' | t }}:</strong> {{ lastQuestion() }}</p>
          <p><strong>{{ 'knowledge.answer' | t }}:</strong></p>
          <p>{{ answer()?.answer }}</p>
          @if ((answer()?.citations?.length ?? 0) === 0) { <p class="muted">{{ 'knowledge.noAnswer' | t }}</p> }
          <h3>{{ 'knowledge.citations' | t }}</h3>
          @for (c of answer()?.citations ?? []; track c.chunkId) {
            <p><strong>[{{ c.chunkId }}]</strong> {{ c.documentName }} (v{{ c.documentVersion }})@if (c.page) { · {{ 'knowledge.page' | t }} {{ c.page }} }<br /><span class="muted">{{ c.excerpt }}</span></p>
          }
          <p class="muted">{{ 'executions.tokenUsage' | t }}: {{ answer()?.tokenUsage?.totalTokens ?? 0 }} · {{ 'executions.title' | t }}: {{ answer()?.executionId }}</p>
        </mat-card-content>
      </mat-card>
    }
    <h2>{{ 'knowledge.conversationHistory' | t }}</h2>
    @if (conversations().length === 0) { <app-empty-state messageKey="common.empty" /> }
    @for (c of conversations(); track c.id) {
      <mat-card class="row-card">
        <mat-card-content>
          <div><strong>{{ c.title ?? c.id }}</strong><br /><span class="muted">{{ c.updatedAt ?? c.createdAt }} · {{ c.messageCount ?? 0 }} {{ 'knowledge.messages' | t }}</span></div>
          <button mat-button (click)="openConversation(c)">{{ 'common.view' | t }}</button>
          <button mat-button color="warn" (click)="deleteConversation(c)">{{ 'common.delete' | t }}</button>
        </mat-card-content>
        @if (openConversationId() === c.id && c.messages) {
          <mat-card-content>
            @for (m of c.messages ?? []; track m.id) {
              <p><strong>{{ m.role === 'user' ? ('knowledge.you' | t) : ('knowledge.assistant' | t) }}:</strong> {{ m.content }}</p>
            }
          </mat-card-content>
        }
      </mat-card>
    }
  `,
  styles: [`.ask-form{display:flex;flex-direction:column;gap:8px;margin:16px 0}.row-card{margin:8px 0}.row-card mat-card-content{display:flex;gap:16px;align-items:center;flex-wrap:wrap}.muted{color:var(--nexus-muted);font-size:13px}.error{color:#c62828}`],
})
export class KnowledgeQaComponent implements OnDestroy {
  private readonly auth = inject(AuthService);
  private readonly knowledge = inject(KnowledgeService);
  private readonly executions = inject(ExecutionsService);
  private readonly signalr = inject(SignalRService);
  private readonly fb = inject(FormBuilder);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(TranslateService);

  readonly form = this.fb.group({ question: ['', Validators.required] });
  readonly asking = signal(false);
  readonly askError = signal('');
  readonly answer = signal<KnowledgeAnswer | null>(null);
  readonly lastQuestion = signal('');
  readonly conversations = signal<Conversation[]>([]);
  readonly openConversationId = signal<string | null>(null);

  private pollTimer?: ReturnType<typeof setInterval>;
  private subs: Subscription[] = [];
  private currentExecutionId: string | null = null;

  constructor() {
    this.loadConversations();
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

  loadConversations(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    this.knowledge.listConversations(orgId, { page: 1, pageSize: 20, sort: 'updatedAt:desc' }).subscribe({
      next: (p) => this.conversations.set(p.items),
      error: () => this.conversations.set([]),
    });
  }

  ask(): void {
    const orgId = this.auth.organizationId();
    if (!orgId || this.form.invalid) return;
    const question = this.form.value.question ?? '';
    this.asking.set(true);
    this.askError.set('');
    this.answer.set(null);
    this.lastQuestion.set(question);
    this.knowledge.ask(orgId, { question, language: this.i18n.currentLang, topK: 5 }).subscribe({
      next: (accepted) => {
        this.currentExecutionId = accepted.executionId;
        this.snack.open(this.i18n.t('knowledge.askAccepted'), undefined, { duration: 3000 });
        this.pollAnswer(accepted.executionId);
        this.loadConversations();
      },
      error: (err: unknown) => {
        this.asking.set(false);
        this.askError.set(this.i18n.t(errorKey(err)));
      },
    });
  }

  /** Poll the execution (REST is the source of truth; SignalR may deliver first). */
  private pollAnswer(executionId: string): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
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
          if (out && typeof out.answer === 'string') {
            this.answer.set({ ...out, executionId });
          } else {
            this.askError.set(this.i18n.t('knowledge.noAnswer'));
          }
          this.loadConversations();
        } else if (e.status === 'failed' || e.status === 'cancelled' || e.status === 'timed_out') {
          if (this.pollTimer) clearInterval(this.pollTimer);
          this.asking.set(false);
          this.askError.set(e.error ? `${e.error.code} — ${e.error.message}` : this.i18n.t('errors.serverError'));
        }
      },
      error: (err: unknown) => {
        if (this.pollTimer) clearInterval(this.pollTimer);
        this.asking.set(false);
        this.askError.set(this.i18n.t(errorKey(err)));
      },
    });
  }

  openConversation(c: Conversation): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    if (this.openConversationId() === c.id) { this.openConversationId.set(null); return; }
    this.knowledge.getConversation(orgId, c.id).subscribe({
      next: (full) => {
        this.conversations.update((list) => list.map((x) => (x.id === full.id ? full : x)));
        this.openConversationId.set(full.id);
      },
    });
  }

  deleteConversation(c: Conversation): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    if (!window.confirm(this.i18n.t('knowledge.deleteConversation'))) return;
    this.knowledge.deleteConversation(orgId, c.id).subscribe({
      next: () => this.conversations.update((list) => list.filter((x) => x.id !== c.id)),
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }
}
