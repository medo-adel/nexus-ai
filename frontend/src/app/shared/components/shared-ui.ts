import { Component, Input, inject } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { ApiError } from '../../core/http/models';

/** Map an ApiError to an i18n key (error codes are language-independent, §3.6). */
export function errorKey(err: unknown): string {
  const e = err instanceof ApiError ? err : null;
  switch (e?.code) {
    case 'unauthorized':
    case 'refresh_token_invalid':
      return 'errors.unauthorized';
    case 'forbidden':
      return 'errors.forbidden';
    case 'not_found':
      return 'errors.notFound';
    case 'conflict':
    case 'idempotency_conflict':
      return 'errors.conflict';
    case 'validation_failed':
    case 'invalid_request':
      return 'errors.validationFailed';
    case 'rate_limited':
      return 'errors.rateLimited';
    case 'approval_expired':
      return 'errors.approvalExpired';
    case 'file_too_large':
      return 'errors.fileTooLarge';
    case 'unsupported_media_type':
      return 'errors.unsupportedMediaType';
    case 'unprocessable':
      return 'errors.unprocessable';
    case 'network_error':
      return 'errors.networkError';
    default:
      return e && e.status >= 500 ? 'errors.serverError' : 'errors.serverError';
  }
}

@Component({
  selector: 'app-loading',
  standalone: true,
  imports: [MatProgressSpinnerModule, TranslatePipe],
  template: `<div class="center"><mat-spinner diameter="36"></mat-spinner><p>{{ 'common.loading' | t }}</p></div>`,
  styles: [`.center{display:flex;flex-direction:column;align-items:center;gap:12px;padding:32px 0}`],
})
export class LoadingComponent {}

@Component({
  selector: 'app-error-panel',
  standalone: true,
  imports: [MatCardModule, MatButtonModule, TranslatePipe],
  template: `
    <mat-card class="error-card">
      <mat-card-content>
        <p>{{ messageKey | t }}</p>
        @if (detail) { <p class="detail">{{ detail }}</p> }
      </mat-card-content>
      @if (showRetry) {
        <mat-card-actions>
          <button mat-button (click)="retry.emit()">{{ 'common.retry' | t }}</button>
        </mat-card-actions>
      }
    </mat-card>
  `,
  styles: [`.error-card{border-inline-start:4px solid #c62828;margin:16px 0}.detail{color:var(--nexus-muted);font-size:13px}`],
})
export class ErrorPanelComponent {
  @Input() messageKey = 'common.error';
  @Input() detail = '';
  @Input() showRetry = false;
  @Input() retry: { emit(): void } = { emit() {} };
}

@Component({
  selector: 'app-empty-state',
  standalone: true,
  imports: [TranslatePipe],
  template: `<div class="empty"><p>{{ messageKey | t }}</p></div>`,
  styles: [`.empty{padding:32px 0;text-align:center;color:var(--nexus-muted)}`],
})
export class EmptyStateComponent {
  @Input() messageKey = 'common.empty';
}

@Component({
  selector: 'app-confirm-dialog',
  standalone: true,
  imports: [MatDialogModule, MatButtonModule, TranslatePipe],
  template: `
    <h2 mat-dialog-title>{{ titleKey | t }}</h2>
    <mat-dialog-content><p>{{ messageKey | t }}</p></mat-dialog-content>
    <mat-dialog-actions align="end">
      <button mat-button [mat-dialog-close]="false">{{ 'common.cancel' | t }}</button>
      <button mat-raised-button color="warn" [mat-dialog-close]="true">{{ 'common.confirm' | t }}</button>
    </mat-dialog-actions>
  `,
})
export class ConfirmDialogComponent {
  @Input() titleKey = 'common.confirm';
  @Input() messageKey = 'common.confirm';
  private readonly ref = inject(MatDialogRef<ConfirmDialogComponent>);
  close(value: boolean): void {
    this.ref.close(value);
  }
}
