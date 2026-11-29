/* COPIED from frontend/src/app/core (same path) — Phase 7 sharing decision:
 * no shared Angular workspace library exists in Phase 7, so the mobile app
 * carries a copy of the contract-faithful core (ApiClient, auth, i18n,
 * SignalR). The API contract (docs/api/01-rest-api-contracts.md) is the
 * source of truth; if the web copy changes, copy it here too. */
import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Observable, throwError } from 'rxjs';
import { catchError } from 'rxjs/operators';
import { AppConfigService } from '../config/app-config.service';
import { ApiError, ApiErrorBody, ListParams, Page } from './models';

/**
 * Typed, versioned API client (contract §2: /api/v1).
 * Every request: X-Correlation-ID header (new UUID per request), JSON.
 * Errors are normalised to ApiError from the contract error envelope (§3.5).
 * No feature code calls HttpClient or a URL directly — it goes through here.
 */
@Injectable({ providedIn: 'root' })
export class ApiClient {
  private readonly http = inject(HttpClient);
  private readonly config = inject(AppConfigService);

  private url(path: string): string {
    return `${this.config.apiV1}${path}`;
  }

  /** Organisation-scoped base, e.g. /organizations/{orgId}/agents */
  org(orgId: string): string {
    return `/organizations/${orgId}`;
  }

  static newCorrelationId(): string {
    return typeof crypto !== 'undefined' && 'randomUUID' in crypto
      ? crypto.randomUUID()
      : `corr-${Date.now()}-${Math.floor(Math.random() * 1e9)}`;
  }

  static newIdempotencyKey(): string {
    return ApiClient.newCorrelationId();
  }

  static toHttpError(err: unknown): ApiError {
    if (err instanceof ApiError) return err;
    if (err instanceof HttpErrorResponse) {
      const body = err.error as { error?: ApiErrorBody } | null;
      return new ApiError(err.status, body?.error ?? null);
    }
    return new ApiError(0, null);
  }

  private handle<T>(): (source: Observable<T>) => Observable<T> {
    return (source) =>
      source.pipe(
        catchError((err: unknown) => throwError(() => ApiClient.toHttpError(err))),
      );
  }

  get<T>(path: string, params?: ListParams): Observable<T> {
    let httpParams = new HttpParams();
    if (params) {
      for (const [k, v] of Object.entries(params)) {
        if (v !== undefined && v !== null && v !== '') {
          httpParams = httpParams.set(k, String(v));
        }
      }
    }
    return this.http.get<T>(this.url(path), { params: httpParams }).pipe(this.handle<T>());
  }

  post<T>(path: string, body: unknown, idempotencyKey?: string): Observable<T> {
    return this.http
      .post<T>(this.url(path), body, {
        headers: idempotencyKey ? { 'Idempotency-Key': idempotencyKey } : {},
      })
      .pipe(this.handle<T>());
  }

  put<T>(path: string, body: unknown): Observable<T> {
    return this.http.put<T>(this.url(path), body).pipe(this.handle<T>());
  }

  patch<T>(path: string, body: unknown): Observable<T> {
    return this.http.patch<T>(this.url(path), body).pipe(this.handle<T>());
  }

  delete(path: string): Observable<void> {
    return this.http.delete<void>(this.url(path)).pipe(this.handle<void>());
  }

  /** Multipart upload (knowledge documents, contract §10.3). */
  upload<T>(path: string, form: FormData, idempotencyKey?: string): Observable<T> {
    return this.http
      .post<T>(this.url(path), form, {
        headers: idempotencyKey ? { 'Idempotency-Key': idempotencyKey } : {},
      })
      .pipe(this.handle<T>());
  }

  /** Unauthenticated liveness endpoint (GET /health on the API root, not /api/v1). */
  liveness(): Observable<unknown> {
    return this.http.get(`${this.config.apiBaseUrl}/health`).pipe(this.handle<unknown>());
  }

  listParams(page: number, pageSize: number, extra?: Omit<ListParams, 'page' | 'pageSize'>): ListParams {
    return { page, pageSize, ...extra };
  }
}

export type { Page };
