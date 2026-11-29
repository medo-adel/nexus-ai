import { Component, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { TranslateService } from '../../core/i18n/translate.service';
import { AuthService } from '../../core/auth/auth.service';
import { TasksService } from './tasks.service';
import { LoadingComponent, EmptyStateComponent, errorKey } from '../../shared/components/shared-ui';
import { TaskItem } from '../../core/http/models';

/** Task list (contract §12): status changes + assign. Re-open is status "open" from completed only. */
@Component({
  selector: 'app-tasks',
  standalone: true,
  imports: [MatButtonModule, MatCardModule, MatSnackBarModule, TranslatePipe, LoadingComponent, EmptyStateComponent],
  template: `
    <h1>{{ 'tasks.title' | t }}</h1>
    @if (loading()) { <app-loading /> }
    @if (error()) { <p class="error">{{ error() | t }}</p> }
    @if (!loading() && !error()) {
      @if (tasks().length === 0) { <app-empty-state messageKey="tasks.noTasks" /> }
      @for (t of tasks(); track t.id) {
        <mat-card class="row-card">
          <mat-card-content>
            <div><strong>{{ t.title }}</strong><br /><span class="muted">{{ t.description ?? '' }}</span></div>
            <span class="status">{{ t.status }}</span>
            <span class="muted">{{ t.priority }}</span>
            @if (t.status !== 'completed' && t.status !== 'cancelled') {
              <button mat-button (click)="setStatus(t, 'in_progress')">{{ 'tasks.inProgress' | t }}</button>
              <button mat-button (click)="setStatus(t, 'completed')">{{ 'tasks.complete' | t }}</button>
            }
            @if (t.status === 'completed') {
              <button mat-button (click)="setStatus(t, 'open')">{{ 'tasks.reopen' | t }}</button>
            }
          </mat-card-content>
        </mat-card>
      }
      <div class="pager">
        <button mat-button (click)="prevPage()" [disabled]="page() <= 1">{{ 'common.previous' | t }}</button>
        <span>{{ 'common.page' | t }} {{ page() }} {{ 'common.of' | t }} {{ totalPages() }}</span>
        <button mat-button (click)="nextPage()" [disabled]="!hasNext()">{{ 'common.next' | t }}</button>
      </div>
    }
  `,
  styles: [`.row-card{margin:8px 0}.row-card mat-card-content{display:flex;gap:16px;align-items:center;flex-wrap:wrap}.muted{color:var(--nexus-muted);font-size:13px}.status{font-weight:600}.error{color:#c62828}.pager{display:flex;gap:12px;align-items:center;margin-top:12px}`],
})
export class TasksComponent {
  private readonly auth = inject(AuthService);
  private readonly tasksSvc = inject(TasksService);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(TranslateService);

  readonly tasks = signal<TaskItem[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly page = signal(1);
  readonly totalPages = signal(1);

  constructor() { this.load(); }

  hasNext(): boolean { return this.page() < this.totalPages(); }

  load(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    this.tasksSvc.list(orgId, { page: this.page(), pageSize: 20, sort: 'createdAt:desc' }).subscribe({
      next: (p) => { this.tasks.set(p.items); this.totalPages.set(p.totalPages); this.loading.set(false); },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }

  setStatus(t: TaskItem, status: string): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    this.tasksSvc.patch(orgId, t.id, { status }).subscribe({
      next: (updated) => {
        this.tasks.update((list) => list.map((x) => (x.id === updated.id ? updated : x)));
        this.snack.open(this.i18n.t('tasks.taskUpdated'), undefined, { duration: 3000 });
      },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }

  prevPage(): void { if (this.page() > 1) { this.page.update((p) => p - 1); this.load(); } }
  nextPage(): void { if (this.hasNext()) { this.page.update((p) => p + 1); this.load(); } }
}
