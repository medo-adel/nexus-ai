/* COPIED from frontend/src/app/features (same path) — see mobile/src/app/core note. */
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/http/api-client';
import { Execution, ExecutionStep, ListParams, Page } from '../../core/http/models';

/** Executions (contract §9). 409 rules are surfaced by the API and shown honestly by the UI. */
@Injectable({ providedIn: 'root' })
export class ExecutionsService {
  private readonly api = inject(ApiClient);

  list(orgId: string, params: ListParams): Observable<Page<Execution>> {
    return this.api.get<Page<Execution>>(this.api.org(orgId) + '/executions', params);
  }

  get(orgId: string, executionId: string): Observable<Execution> {
    return this.api.get<Execution>(`${this.api.org(orgId)}/executions/${executionId}`);
  }

  getStep(orgId: string, executionId: string, stepId: string): Observable<ExecutionStep> {
    return this.api.get<ExecutionStep>(`${this.api.org(orgId)}/executions/${executionId}/steps/${stepId}`);
  }

  pause(orgId: string, executionId: string): Observable<Execution> {
    return this.api.post<Execution>(`${this.api.org(orgId)}/executions/${executionId}/pause`, {});
  }

  resume(orgId: string, executionId: string): Observable<Execution> {
    return this.api.post<Execution>(`${this.api.org(orgId)}/executions/${executionId}/resume`, {});
  }

  cancel(orgId: string, executionId: string, reason?: string): Observable<Execution> {
    return this.api.post<Execution>(`${this.api.org(orgId)}/executions/${executionId}/cancel`, { reason });
  }

  /** Retry is checkpoint-resume (ADR-012); only failed executions (409 otherwise). */
  retry(orgId: string, executionId: string): Observable<Execution> {
    return this.api.post<Execution>(
      `${this.api.org(orgId)}/executions/${executionId}/retry`,
      {},
      ApiClient.newIdempotencyKey(),
    );
  }
}
