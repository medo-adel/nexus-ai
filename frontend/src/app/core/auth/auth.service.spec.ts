import { TestBed } from '@angular/core/testing';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideHttpClient } from '@angular/common/http';
import { Router } from '@angular/router';
import { AuthService } from './auth.service';

function fakeJwt(payload: Record<string, unknown>): string {
  const b64 = (o: unknown) =>
    btoa(JSON.stringify(o)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${b64({ alg: 'none' })}.${b64(payload)}.sig`;
}

describe('AuthService (contract §4: JWT claims carry permissions)', () => {
  let service: AuthService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        AuthService,
        { provide: Router, useValue: { navigate: () => Promise.resolve(true) } },
      ],
    });
    service = TestBed.inject(AuthService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('stores the session on login and reads permissions/roles/org from the JWT', () => {
    const token = fakeJwt({
      sub: 'u1',
      email: 'mohamed@example.com',
      organization_id: 'org-1',
      org_lang: 'ar',
      user_lang: 'en',
      role: ['Owner'],
      permission: ['approvals.decide', 'knowledge.ask'],
    });
    service.login('mohamed@example.com', 'secret').subscribe((res) => {
      expect(res.user.email).toBe('mohamed@example.com');
    });
    const req = httpMock.expectOne((r) => r.url.endsWith('/auth/login'));
    req.flush({
      accessToken: token,
      accessTokenExpiresAt: new Date().toISOString(),
      refreshToken: 'refresh-1',
      refreshTokenExpiresAt: new Date().toISOString(),
      user: { id: 'u1', email: 'mohamed@example.com', fullName: 'Mohamed', organizationId: 'org-1', role: 'Owner', language: 'en', createdAt: new Date().toISOString() },
    });
    expect(service.isAuthenticated()).toBeTrue();
    expect(service.organizationId()).toBe('org-1');
    expect(service.hasPermission('approvals.decide')).toBeTrue();
    expect(service.hasPermission('billing.update')).toBeFalse();
    expect(service.userLanguage).toBe('en');
    expect(service.orgLanguage).toBe('ar');
  });

  it('login failure surfaces a 401 ApiError', () => {
    service.login('bad@example.com', 'wrong').subscribe({ error: (e) => expect(e.status).toBe(401) });
    const req = httpMock.expectOne((r) => r.url.endsWith('/auth/login'));
    req.flush({ error: { code: 'unauthorized', message: 'Wrong email or password.' } }, { status: 401, statusText: 'Unauthorized' });
  });
});
