import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/http/api-client';
import { Agent, AgentType, Execution, ListParams, Page, Tool } from '../../core/http/models';

/** Agents + tools (contract §§6–7). */
@Injectable({ providedIn: 'root' })
export class AgentsService {
  private readonly api = inject(ApiClient);

  list(orgId: string, params: ListParams): Observable<Page<Agent>> {
    return this.api.get<Page<Agent>>(this.api.org(orgId) + '/agents', params);
  }

  get(orgId: string, agentId: string): Observable<Agent> {
    return this.api.get<Agent>(`${this.api.org(orgId)}/agents/${agentId}`);
  }

  create(orgId: string, body: Partial<Agent>): Observable<Agent> {
    return this.api.post<Agent>(this.api.org(orgId) + '/agents', body, ApiClient.newIdempotencyKey());
  }

  update(orgId: string, agentId: string, body: Partial<Agent>): Observable<Agent> {
    return this.api.put<Agent>(`${this.api.org(orgId)}/agents/${agentId}`, body);
  }

  patch(orgId: string, agentId: string, body: Record<string, unknown>): Observable<Agent> {
    return this.api.patch<Agent>(`${this.api.org(orgId)}/agents/${agentId}`, body);
  }

  delete(orgId: string, agentId: string): Observable<void> {
    return this.api.delete(`${this.api.org(orgId)}/agents/${agentId}`);
  }

  executions(orgId: string, agentId: string, params: ListParams): Observable<Page<Execution>> {
    return this.api.get<Page<Execution>>(`${this.api.org(orgId)}/agents/${agentId}/executions`, params);
  }

  types(orgId: string): Observable<{ agentTypes: AgentType[] }> {
    return this.api.get<{ agentTypes: AgentType[] }>(this.api.org(orgId) + '/agents/types');
  }

  listTools(orgId: string): Observable<{ tools: Tool[] }> {
    return this.api.get<{ tools: Tool[] }>(this.api.org(orgId) + '/tools');
  }

  patchTool(orgId: string, tool: string, body: { enabled?: boolean; config?: Record<string, unknown> }): Observable<Tool> {
    return this.api.patch<Tool>(`${this.api.org(orgId)}/tools/${tool}`, body);
  }
}
