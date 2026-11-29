/* COPIED from frontend/src/app/core (same path) — Phase 7 sharing decision:
 * no shared Angular workspace library exists in Phase 7, so the mobile app
 * carries a copy of the contract-faithful core (ApiClient, auth, i18n,
 * SignalR). The API contract (docs/api/01-rest-api-contracts.md) is the
 * source of truth; if the web copy changes, copy it here too. */
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { Observable, tap } from 'rxjs';
import { ApiClient } from '../http/api-client';
import { AuthResponse, User } from '../http/models';

const ACCESS_KEY = 'nexus.access_token';
const REFRESH_KEY = 'nexus.refresh_token';
const USER_KEY = 'nexus.user';

/** JWT claim names (backend JwtClaimNames): sub, email, organization_id, role, permission, org_lang, user_lang. */
interface JwtPayload {
  sub?: string;
  email?: string;
  organization_id?: string;
  org_lang?: string;
  user_lang?: string;
  role?: string | string[];
  permission?: string | string[];
  exp?: number;
}

function decodeJwt(token: string): JwtPayload | null {
  try {
    const part = token.split('.')[1];
    const json = atob(part.replace(/-/g, '+').replace(/_/g, '/'));
    return JSON.parse(json) as JwtPayload;
  } catch {
    return null;
  }
}

function asArray(v: string | string[] | undefined): string[] {
  if (!v) return [];
  return Array.isArray(v) ? v : [v];
}

/**
 * Auth: login / refresh / logout / me (contract §4).
 * Access token: 15 min JWT. Refresh token: opaque, rotated on every use.
 * Tokens live in localStorage (single-page app; no httpOnly cookie exists
 * in the v1 contract). Phase 8 decision — ACCEPTED RISK, needs Mohamed's
 * approval (see docs/security/phase8-security-review.md): moving tokens to
 * memory-only would force a re-login on every reload while the 30-day
 * refresh token — the real secret — would stay in localStorage anyway, so
 * the gain is marginal; the proper fix (httpOnly cookies + CSRF) changes
 * the v1 auth contract and is deferred to post-v1 hardening. Compensating
 * controls: 15-min access tokens, refresh rotation + family revocation on
 * reuse, API security headers, production CSP, Angular default escaping
 * (no innerHTML / bypassSecurityTrust anywhere in the apps).
 * UI permission checks are UX only — the server enforces every
 * permission (contract §3.3).
 */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly api = inject(ApiClient);
  private readonly router = inject(Router);

  private readonly userSignal = signal<User | null>(this.readStoredUser());
  readonly user = this.userSignal.asReadonly();
  readonly isAuthenticated = computed(() => this.user() !== null);
  readonly organizationId = computed(() => this.user()?.organizationId ?? null);

  private claimsSignal = signal<JwtPayload | null>(this.readClaims());
  readonly permissions = computed(() => asArray(this.claimsSignal()?.permission));
  readonly roles = computed(() => asArray(this.claimsSignal()?.role));

  hasPermission(permission: string): boolean {
    return this.permissions().includes(permission) || this.permissions().includes('*');
  }

  hasAnyPermission(...permissions: string[]): boolean {
    return permissions.some((p) => this.hasPermission(p));
  }

  get accessToken(): string | null {
    return localStorage.getItem(ACCESS_KEY);
  }

  get refreshToken(): string | null {
    return localStorage.getItem(REFRESH_KEY);
  }

  /** Organisation default language from the JWT org_lang claim. */
  get orgLanguage(): 'ar' | 'en' {
    return this.claimsSignal()?.org_lang === 'en' ? 'en' : 'ar';
  }

  /** Per-user override from the JWT user_lang claim, if set. */
  get userLanguage(): 'ar' | 'en' | null {
    const l = this.claimsSignal()?.user_lang;
    return l === 'ar' || l === 'en' ? l : null;
  }

  login(email: string, password: string): Observable<AuthResponse> {
    return this.api.post<AuthResponse>('/auth/login', { email, password }).pipe(
      tap((res) => this.storeSession(res)),
    );
  }

  refresh(): Observable<AuthResponse> {
    const token = this.refreshToken;
    if (!token) throw new Error('no refresh token');
    return this.api.post<AuthResponse>('/auth/refresh', { refreshToken: token }).pipe(
      tap((res) => this.storeSession(res)),
    );
  }

  logout(): void {
    const token = this.refreshToken;
    if (token && this.accessToken) {
      // Best effort; navigation must not wait for it.
      this.api.post<void>('/auth/logout', { refreshToken: token }).subscribe({ error: () => undefined });
    }
    this.clearSession();
    void this.router.navigate(['/login']);
  }

  logoutAll(): Observable<void> {
    return this.api.post<void>('/auth/logout-all', {}).pipe(tap(() => this.clearSession()));
  }

  me(): Observable<User> {
    return this.api.get<User>('/auth/me').pipe(tap((u) => this.setUser(u)));
  }

  changePassword(currentPassword: string, newPassword: string): Observable<void> {
    return this.api.post<void>('/auth/change-password', { currentPassword, newPassword });
  }

  forgotPassword(email: string): Observable<{ message: string }> {
    return this.api.post<{ message: string }>('/auth/forgot-password', { email });
  }

  private storeSession(res: AuthResponse): void {
    localStorage.setItem(ACCESS_KEY, res.accessToken);
    localStorage.setItem(REFRESH_KEY, res.refreshToken);
    this.setUser(res.user);
    this.claimsSignal.set(decodeJwt(res.accessToken));
  }

  private setUser(user: User): void {
    localStorage.setItem(USER_KEY, JSON.stringify(user));
    this.userSignal.set(user);
  }

  private clearSession(): void {
    localStorage.removeItem(ACCESS_KEY);
    localStorage.removeItem(REFRESH_KEY);
    localStorage.removeItem(USER_KEY);
    this.userSignal.set(null);
    this.claimsSignal.set(null);
  }

  private readStoredUser(): User | null {
    try {
      const raw = localStorage.getItem(USER_KEY);
      return raw ? (JSON.parse(raw) as User) : null;
    } catch {
      return null;
    }
  }

  private readClaims(): JwtPayload | null {
    const token = localStorage.getItem(ACCESS_KEY);
    return token ? decodeJwt(token) : null;
  }
}
