import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/http/api-client';
import {
  ListParams,
  LivenessHealth,
  MonitoringAuditLogEntry,
  MonitoringOverview,
  Page,
} from '../../core/http/models';

/**
 * Monitoring (contract §14). Phase 8: the backend now implements the
 * §14 endpoints (overview, audit-log, executions/agents stats,
 * authenticated health), so this screen reads real org totals instead
 * of deriving first-page counts from list endpoints.
 */
@Injectable({ providedIn: 'root' })
export class MonitoringService {
  private readonly api = inject(ApiClient);

  overview(orgId: string): Observable<MonitoringOverview> {
    return this.api.get<MonitoringOverview>(this.api.org(orgId) + '/monitoring/overview');
  }

  auditLog(orgId: string, params: ListParams): Observable<Page<MonitoringAuditLogEntry>> {
    return this.api.get<Page<MonitoringAuditLogEntry>>(
      this.api.org(orgId) + '/monitoring/audit-log',
      params,
    );
  }

  /** Authenticated, organisation-scoped health (§14.5) — same checks as /ready. */
  health(orgId: string): Observable<LivenessHealth> {
    return this.api.get<LivenessHealth>(this.api.org(orgId) + '/monitoring/health');
  }
}
