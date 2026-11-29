import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/http/api-client';
import { ListParams, Page, TaskItem } from '../../core/http/models';

/** Tasks (contract §12). */
@Injectable({ providedIn: 'root' })
export class TasksService {
  private readonly api = inject(ApiClient);

  list(orgId: string, params: ListParams): Observable<Page<TaskItem>> {
    return this.api.get<Page<TaskItem>>(this.api.org(orgId) + '/tasks', params);
  }

  get(orgId: string, taskId: string): Observable<TaskItem> {
    return this.api.get<TaskItem>(`${this.api.org(orgId)}/tasks/${taskId}`);
  }

  create(orgId: string, body: { title: string; description?: string; priority?: string; assigneeId?: string; workflowId?: string; dueAt?: string }): Observable<TaskItem> {
    return this.api.post<TaskItem>(this.api.org(orgId) + '/tasks', body, ApiClient.newIdempotencyKey());
  }

  patch(orgId: string, taskId: string, body: { title?: string; description?: string; status?: string; priority?: string; dueAt?: string }): Observable<TaskItem> {
    return this.api.patch<TaskItem>(`${this.api.org(orgId)}/tasks/${taskId}`, body);
  }

  delete(orgId: string, taskId: string): Observable<void> {
    return this.api.delete(`${this.api.org(orgId)}/tasks/${taskId}`);
  }

  assign(orgId: string, taskId: string, assigneeId: string): Observable<TaskItem> {
    return this.api.post<TaskItem>(`${this.api.org(orgId)}/tasks/${taskId}/assign`, { assigneeId });
  }
}
