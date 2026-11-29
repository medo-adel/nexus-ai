import { test, expect, Route } from '@playwright/test';
import { login, ORG_ID } from './mocks';

/**
 * First use case (contract §§10, 9.5): login → upload → ask → cited answer → report.
 * Mocked API: the execution GET returns a completed execution whose output is
 * the answer object with citations.
 */
test('first use case: upload, ask, cited answer, report', async ({ page }) => {
  await login(page);

  const docId = 'e5f6a7b8-5555-6666-7777-888899990000';
  const execId = 'd4e5f6a7-4444-5555-6666-777788889999';

  await page.route(`**/api/v1/organizations/${ORG_ID}/knowledge/documents*`, async (route: Route) => {
    if (route.request().method() === 'POST') {
      await route.fulfill({ status: 202, contentType: 'application/json', body: JSON.stringify({ id: docId, organizationId: ORG_ID, fileName: 'handbook.pdf', status: 'uploaded', version: 1, createdAt: new Date().toISOString() }) });
    } else {
      await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ items: [{ id: docId, organizationId: ORG_ID, title: 'handbook.pdf', originalFileName: 'Employee Handbook 2026.pdf', fileType: 'pdf', contentType: 'application/pdf', fileSizeBytes: 1024, language: 'ar', version: 1, status: 'indexed', chunkCount: 42, error: null, uploadedBy: 'u1', createdAt: new Date().toISOString(), updatedAt: null }], page: 1, pageSize: 20, totalItems: 1, totalPages: 1, hasNextPage: false, hasPreviousPage: false }) });
    }
  });

  await page.route(`**/api/v1/organizations/${ORG_ID}/knowledge/ask`, async (route: Route) => {
    await route.fulfill({ status: 202, contentType: 'application/json', body: JSON.stringify({ executionId: execId, conversationId: 'conv-1', status: 'queued', createdAt: new Date().toISOString() }) });
  });

  await page.route(`**/api/v1/organizations/${ORG_ID}/executions/${execId}`, async (route: Route) => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        id: execId, organizationId: ORG_ID, workflowId: null, workflowVersion: null, workflowName: 'Knowledge Assistant',
        userId: 'u1', status: 'completed', currentAgentType: 'research', input: {}, steps: [],
        output: {
          answer: 'Annual leave is 21 working days per year.',
          language: 'en',
          citations: [{ documentId: docId, documentName: 'handbook.pdf', documentVersion: 1, chunkId: 'chunk-0007', excerpt: 'Employees are entitled to 21 working days of annual leave.', page: 3 }],
          tokenUsage: { promptTokens: 2400, completionTokens: 320, totalTokens: 2720 },
          executionId: execId,
        },
        tokenUsage: { promptTokens: 2400, completionTokens: 320, totalTokens: 2720 },
        costEstimate: { amount: 0, currency: 'USD', basis: 'local-compute' },
        error: null, startedAt: new Date().toISOString(), completedAt: new Date().toISOString(),
        createdAt: new Date().toISOString(), updatedAt: new Date().toISOString(),
      }),
    });
  });

  await page.route(`**/api/v1/organizations/${ORG_ID}/conversations*`, async (route: Route) => {
    await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ items: [], page: 1, pageSize: 20, totalItems: 0, totalPages: 1, hasNextPage: false, hasPreviousPage: false }) });
  });

  // Upload a document.
  await page.goto('/knowledge');
  const fileInput = page.locator('input[type=file]');
  await fileInput.setInputFiles({ name: 'handbook.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4 fake') });
  await page.getByRole('button', { name: /رفع مستند|Upload document/ }).click();
  await expect(page.getByText(/handbook.pdf/)).toBeVisible({ timeout: 15_000 });

  // Ask a question and expect a cited answer + report view.
  await page.goto('/knowledge/ask');
  await page.getByLabel(/سؤالك|Your question/).fill('What is the annual leave policy?');
  await page.getByRole('button', { name: /اسأل|Ask/ }).click();
  await expect(page.getByText('Annual leave is 21 working days per year.')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByText('chunk-0007')).toBeVisible();
  await expect(page.getByText('handbook.pdf')).toBeVisible();
});
