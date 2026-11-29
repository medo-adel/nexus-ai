import { HttpErrorResponse } from '@angular/common/http';
import { ApiClient } from './api-client';
import { ApiError } from './models';

describe('ApiClient error mapping (contract §3.5 error envelope)', () => {
  it('maps a 409 conflict envelope to an ApiError with the stable code', () => {
    const resp = new HttpErrorResponse({
      status: 409,
      error: { error: { code: 'conflict', message: 'Execution already finished.' } },
    });
    const err = ApiClient.toHttpError(resp);
    expect(err).toBeInstanceOf(ApiError);
    expect(err.status).toBe(409);
    expect(err.code).toBe('conflict');
    expect(err.message).toBe('Execution already finished.');
  });

  it('maps a 410 approval_expired envelope', () => {
    const resp = new HttpErrorResponse({
      status: 410,
      error: { error: { code: 'approval_expired', message: 'Approval expired.' } },
    });
    expect(ApiClient.toHttpError(resp).code).toBe('approval_expired');
  });

  it('maps a network failure (status 0) to network_error', () => {
    const resp = new HttpErrorResponse({ status: 0, error: new ProgressEvent('error') });
    const err = ApiClient.toHttpError(resp);
    expect(err.status).toBe(0);
    expect(err.code).toBe('network_error');
  });

  it('generates a unique correlation id per call', () => {
    expect(ApiClient.newCorrelationId()).not.toBe(ApiClient.newCorrelationId());
    expect(ApiClient.newIdempotencyKey().length).toBeGreaterThan(10);
  });
});
