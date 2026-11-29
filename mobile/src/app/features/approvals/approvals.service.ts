/* COPIED from frontend/src/app/features (same path) — see mobile/src/app/core note. */
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/http/api-client';
import { Approval, ApprovalAuditEntry, ListParams, Page } from '../../core/http/models';

/** Approvals (contract §13). Decide is idempotent; a second decision with a different key is 409. */
@Injectable({ providedIn: 'root' })
export class ApprovalsService {
  private readonly api = inject(ApiClient);

  list(orgId: string, params: ListParams): Observable<Page<Approval>> {
    return this.api.get<Page<Approval>>(this.api.org(orgId) + '/approvals', params);
  }

  get(orgId: string, approvalId: string): Observable<Approval> {
    return this.api.get<Approval>(`${this.api.org(orgId)}/approvals/${approvalId}`);
  }

  decide(
    orgId: string,
    approvalId: string,
    body: { decision: 'approve' | 'reject' | 'request_modification'; comment?: string },
  ): Observable<Approval> {
    return this.api.post<Approval>(
      `${this.api.org(orgId)}/approvals/${approvalId}/decide`,
      body,
      ApiClient.newIdempotencyKey(),
    );
  }

  audit(orgId: string, approvalId: string, params: ListParams): Observable<Page<ApprovalAuditEntry>> {
    return this.api.get<Page<ApprovalAuditEntry>>(`${this.api.org(orgId)}/approvals/${approvalId}/audit`, params);
  }
}
