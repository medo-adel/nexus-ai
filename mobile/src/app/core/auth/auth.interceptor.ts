/* COPIED from frontend/src/app/core (same path) — Phase 7 sharing decision:
 * no shared Angular workspace library exists in Phase 7, so the mobile app
 * carries a copy of the contract-faithful core (ApiClient, auth, i18n,
 * SignalR). The API contract (docs/api/01-rest-api-contracts.md) is the
 * source of truth; if the web copy changes, copy it here too. */
import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { BehaviorSubject, Observable, catchError, filter, switchMap, take, throwError } from 'rxjs';
import { AuthService } from './auth.service';
import { ApiClient } from '../http/api-client';
import { TranslateService } from '../i18n/translate.service';

let refreshing = false;
const refreshDone$ = new BehaviorSubject<boolean>(false);

/**
 * Adds: Authorization Bearer, X-Correlation-ID (one UUID per request),
 * Accept-Language (current UI language — contract §2 language resolution).
 * On 401 (not on /auth/*): refresh once (single-flight), retry the request;
 * refresh failure (incl. refresh_token_invalid / rotated-token reuse) logs out.
 */
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  const i18n = inject(TranslateService);

  // The config file itself and i18n dictionaries are fetched without auth.
  if (req.url.includes('assets/')) {
    return next(req);
  }

  const token = auth.accessToken;
  let request = req.clone({
    setHeaders: {
      'X-Correlation-ID': ApiClient.newCorrelationId(),
      'Accept-Language': i18n.currentLang,
    },
  });
  if (token) {
    request = request.clone({ setHeaders: { Authorization: `Bearer ${token}` } });
  }

  return next(request).pipe(
    catchError((err: unknown) => {
      if (!(err instanceof HttpErrorResponse) || err.status !== 401) {
        return throwError(() => err);
      }
      if (req.url.includes('/auth/')) {
        return throwError(() => err);
      }
      if (!auth.refreshToken) {
        auth.logout();
        return throwError(() => err);
      }
      if (!refreshing) {
        refreshing = true;
        refreshDone$.next(false);
        return auth.refresh().pipe(
          switchMap(() => {
            refreshing = false;
            refreshDone$.next(true);
            const retry = req.clone({
              setHeaders: {
                Authorization: `Bearer ${auth.accessToken ?? ''}`,
                'X-Correlation-ID': ApiClient.newCorrelationId(),
              },
            });
            return next(retry);
          }),
          catchError((refreshErr: unknown) => {
            refreshing = false;
            refreshDone$.next(true);
            auth.logout();
            void router.navigate(['/login']);
            return throwError(() => refreshErr);
          }),
        );
      }
      // A refresh is already running: wait for it, then retry once.
      return refreshDone$.pipe(
        filter((done) => done),
        take(1),
        switchMap(() => {
          if (!auth.accessToken) return throwError(() => err);
          return next(
            req.clone({
              setHeaders: {
                Authorization: `Bearer ${auth.accessToken}`,
                'X-Correlation-ID': ApiClient.newCorrelationId(),
              },
            }),
          );
        }),
      );
    }),
  );
};
