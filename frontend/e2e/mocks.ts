import { Page, Route } from '@playwright/test';

const ORG = 'a1b2c3d4-1111-2222-3333-444455556666';

function b64url(o: unknown): string {
  return Buffer.from(JSON.stringify(o)).toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

export function fakeJwt(): string {
  return `${b64url({ alg: 'none' })}.${b64url({
    sub: '3fa85f64-5717-4562-b3fc-2c963f66afa6',
    email: 'mohamed@example.com',
    organization_id: ORG,
    org_lang: 'ar',
    role: ['Owner'],
    permission: ['*'],
  })}.sig`;
}

export const ORG_ID = ORG;

export async function mockLogin(page: Page): Promise<void> {
  await page.route('**/api/v1/auth/login', async (route: Route) => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        accessToken: fakeJwt(),
        accessTokenExpiresAt: new Date(Date.now() + 15 * 60 * 1000).toISOString(),
        refreshToken: 'refresh-mock',
        refreshTokenExpiresAt: new Date(Date.now() + 30 * 86400 * 1000).toISOString(),
        user: { id: '3fa85f64-5717-4562-b3fc-2c963f66afa6', email: 'mohamed@example.com', fullName: 'Mohamed', organizationId: ORG, role: 'Owner', language: 'ar', createdAt: new Date().toISOString() },
      }),
    });
  });
  // Silence SignalR hub negotiation (no backend in mocked E2E).
  await page.route('**/hubs/**', async (route: Route) => {
    await route.fulfill({ status: 404, body: 'not mocked' });
  });
}

export async function login(page: Page): Promise<void> {
  await mockLogin(page);
  await page.goto('/login');
  await page.getByLabel(/البريد الإلكتروني|Email/).fill('mohamed@example.com');
  await page.getByLabel(/كلمة المرور|Password/).fill('secret');
  await page.getByRole('button', { name: /تسجيل الدخول|Log in/ }).first().click();
  await page.waitForURL('**/dashboard', { timeout: 15_000 });
}
