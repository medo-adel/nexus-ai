import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/http/api-client';
import { ExecutionAccepted, ListParams, Page, WorkflowDefinition } from '../../core/http/models';

/** Workflows (contract §8). NOTE: PUT creates a NEW version with a NEW id (Phase 6) — callers must use the returned id. */
@Injectable({ providedIn: 'root' })
export class WorkflowsService {
  private readonly api = inject(ApiClient);

  list(orgId: string, params: ListParams): Observable<Page<WorkflowDefinition>> {
    return this.api.get<Page<WorkflowDefinition>>(this.api.org(orgId) + '/workflows', params);
  }

  get(orgId: string, workflowId: string, version?: number): Observable<WorkflowDefinition> {
    const suffix = version !== undefined ? `?version=${version}` : '';
    return this.api.get<WorkflowDefinition>(`${this.api.org(orgId)}/workflows/${workflowId}${suffix}`);
  }

  create(orgId: string, body: Record<string, unknown>): Observable<WorkflowDefinition> {
    return this.api.post<WorkflowDefinition>(this.api.org(orgId) + '/workflows', body, ApiClient.newIdempotencyKey());
  }

  /** Full replacement — returns the NEW version (new id). */
  replace(orgId: string, workflowId: string, body: Record<string, unknown>): Observable<WorkflowDefinition> {
    return this.api.put<WorkflowDefinition>(`${this.api.org(orgId)}/workflows/${workflowId}`, body);
  }

  patch(orgId: string, workflowId: string, body: { name?: string; description?: string; status?: string }): Observable<WorkflowDefinition> {
    return this.api.patch<WorkflowDefinition>(`${this.api.org(orgId)}/workflows/${workflowId}`, body);
  }

  delete(orgId: string, workflowId: string): Observable<void> {
    return this.api.delete(`${this.api.org(orgId)}/workflows/${workflowId}`);
  }

  execute(orgId: string, workflowId: string, body: { input: Record<string, unknown>; priority?: string }): Observable<ExecutionAccepted> {
    return this.api.post<ExecutionAccepted>(
      `${this.api.org(orgId)}/workflows/${workflowId}/execute`,
      body,
      ApiClient.newIdempotencyKey(),
    );
  }
}
