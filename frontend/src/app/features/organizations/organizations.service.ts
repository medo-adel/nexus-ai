import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/http/api-client';
import { Invitation, ListParams, Organization, Page, Role, User } from '../../core/http/models';

/** Organizations / users / roles (contract §5). */
@Injectable({ providedIn: 'root' })
export class OrganizationsService {
  private readonly api = inject(ApiClient);

  get(orgId: string): Observable<Organization> {
    return this.api.get<Organization>(`/organizations/${orgId}`);
  }

  update(orgId: string, body: { name: string; defaultLanguage: string }): Observable<Organization> {
    return this.api.put<Organization>(`/organizations/${orgId}`, body);
  }

  updateSettings(orgId: string, body: { defaultLanguage?: string; defaultAgentModel?: string }): Observable<Organization> {
    return this.api.patch<Organization>(`/organizations/${orgId}/settings`, body);
  }

  listUsers(orgId: string, params: ListParams): Observable<Page<User>> {
    return this.api.get<Page<User>>(this.api.org(orgId) + '/users', params);
  }

  invite(orgId: string, body: { email: string; fullName: string; role: string; language: string }): Observable<Invitation> {
    return this.api.post<Invitation>(this.api.org(orgId) + '/users/invite', body, ApiClient.newIdempotencyKey());
  }

  updateUser(orgId: string, userId: string, body: { fullName?: string; language?: string; role?: string }): Observable<User> {
    return this.api.patch<User>(`${this.api.org(orgId)}/users/${userId}`, body);
  }

  deleteUser(orgId: string, userId: string): Observable<void> {
    return this.api.delete(`${this.api.org(orgId)}/users/${userId}`);
  }

  assignRole(orgId: string, userId: string, role: string): Observable<User> {
    return this.api.post<User>(`${this.api.org(orgId)}/users/${userId}/roles`, { role });
  }

  listRoles(orgId: string): Observable<{ roles: Role[] }> {
    return this.api.get<{ roles: Role[] }>(this.api.org(orgId) + '/roles');
  }
}
