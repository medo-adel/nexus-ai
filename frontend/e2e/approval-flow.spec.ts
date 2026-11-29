import { test, expect, Route } from '@playwright/test';
import { login, ORG_ID } from './mocks';

/** Approval flow (contract §13): inbox → detail with 24h expiry → approve → decided state. */
test('approval flow: approve a pending approval', async ({ page }) => {
  await login(page);

  const approvalId = 'e1f2a3b4-1111-2222-3333-444455556666';
  const expiresAt = new Date(Date.now() + 23 * 3600 * 1000).toISOString();
  const approval = {
    id: approvalId, organizationId: ORG_ID, executionId: 'd4e5f6a7-4444-5555-6666-777788889999',
    workflowId: 'c3d4e5f6-3333-4444-5555-666677778888', stepId: 'step-3', stepName: 'Review and send',
    agentType: 'reviewer', status: 'pending', requestedBy: 'system',
    requestedAt: new Date().toISOString(), expiresAt, decidedBy: null, decidedAt: null,
    decision: null, comment: null,
    payload: { summary: 'Send the Q4 sales report to the management mailing list.', details: { recipients: ['management@example.com'] }, artifact: null },
    modificationRequest: null, approvalKind: 'standard', requiredApprovals: 1, approvalsReceived: 0,
  };

  await page.route(`**/api/v1/organizations/${ORG_ID}/approvals*`, async (route: Route) => {
    const url = route.request().url();
    if (url.includes('/decide')) {
      await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ ...approval, status: 'approved', decision: 'approve', decidedBy: 'u1', decidedAt: new Date().toISOString(), comment: 'Looks good.' }) });
    } else if (url.includes('/audit')) {
      await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ items: [{ id: 'a1', approvalId, actorId: 'u1', actorRole: 'Owner', action: 'approved', comment: 'Looks good.', createdAt: new Date().toISOString() }], page: 1, pageSize: 50, totalItems: 1, totalPages: 1, hasNextPage: false, hasPreviousPage: false }) });
    } else if (url.endsWith(`/approvals/${approvalId}`)) {
      await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(approval) });
    } else {
      await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ items: [approval], page: 1, pageSize: 20, totalItems: 1, totalPages: 1, hasNextPage: false, hasPreviousPage: false }) });
    }
  });

  await page.goto('/approvals');
  await expect(page.getByText('Review and send')).toBeVisible({ timeout: 15_000 });
  await page.getByRole('button', { name: /عرض|View/ }).click();
  await expect(page.getByText('Send the Q4 sales report')).toBeVisible();
  await page.getByRole('button', { name: /موافقة|Approve/ }).click();
  await expect(page.getByText(/approve/i)).toBeVisible({ timeout: 15_000 });
});
