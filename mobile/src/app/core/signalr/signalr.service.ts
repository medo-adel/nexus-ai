/* COPIED from frontend/src/app/core (same path) — Phase 7 sharing decision:
 * no shared Angular workspace library exists in Phase 7, so the mobile app
 * carries a copy of the contract-faithful core (ApiClient, auth, i18n,
 * SignalR). The API contract (docs/api/01-rest-api-contracts.md) is the
 * source of truth; if the web copy changes, copy it here too. */
import { Injectable, inject, signal } from '@angular/core';
import * as signalR from '@microsoft/signalr';
import { Subject } from 'rxjs';
import { AppConfigService } from '../config/app-config.service';
import { AuthService } from '../auth/auth.service';

/**
 * SignalR client (messaging contract §5).
 * Hubs: /hubs/executions, /hubs/approvals, /hubs/notifications.
 * Automatic reconnect with back-off; on reconnect the caller re-fetches
 * state via REST (messages are not replayed — contract §5.5).
 *
 * Phase 8: the backend now sends BOTH `document.status_changed` (the
 * original name) AND the contract names `document.ingestion_completed` /
 * `document.ingestion_failed` (payload {documentId, version,
 * chunkCount?|error?}). This client subscribes to all three names.
 * Also: the backend's execution.status_changed payload carries workflowId
 * and currentStepId as null — consumers must not rely on them.
 */
export interface ExecutionStatusEvent {
  executionId: string;
  workflowId?: string | null;
  status: string;
  currentAgentType?: string | null;
  currentStepId?: string | null;
  updatedAt?: string;
}

export interface DocumentStatusEvent {
  documentId: string;
  version?: number;
  chunkCount?: number;
  status?: string;
  error?: { code: string; message: string } | null;
}

@Injectable({ providedIn: 'root' })
export class SignalRService {
  private readonly config = inject(AppConfigService);
  private readonly auth = inject(AuthService);

  readonly connected = signal(false);

  readonly statusChanged$ = new Subject<ExecutionStatusEvent>();
  readonly stepCompleted$ = new Subject<Record<string, unknown>>();
  readonly stepFailed$ = new Subject<Record<string, unknown>>();
  readonly executionCompleted$ = new Subject<Record<string, unknown>>();
  readonly executionFailed$ = new Subject<Record<string, unknown>>();
  readonly approvalRequested$ = new Subject<Record<string, unknown>>();
  readonly approvalDecided$ = new Subject<Record<string, unknown>>();
  readonly approvalExpired$ = new Subject<Record<string, unknown>>();
  /** Fires for document.status_changed AND the contract ingestion event names. */
  readonly documentStatus$ = new Subject<DocumentStatusEvent>();

  private executions?: signalR.HubConnection;
  private approvals?: signalR.HubConnection;
  private notifications?: signalR.HubConnection;
  private started = false;

  async start(): Promise<void> {
    if (this.started || !this.auth.isAuthenticated()) return;
    this.started = true;
    const base = this.config.signalRBaseUrl;
    const options: signalR.IHttpConnectionOptions = {
      accessTokenFactory: () => this.auth.accessToken ?? '',
    };
    this.executions = this.build(`${base}/hubs/executions`, options);
    this.approvals = this.build(`${base}/hubs/approvals`, options);
    this.notifications = this.build(`${base}/hubs/notifications`, options);

    this.executions.on('execution.status_changed', (p: ExecutionStatusEvent) => this.statusChanged$.next(p));
    this.executions.on('execution.step_completed', (p: Record<string, unknown>) => this.stepCompleted$.next(p));
    this.executions.on('execution.step_failed', (p: Record<string, unknown>) => this.stepFailed$.next(p));
    this.executions.on('execution.completed', (p: Record<string, unknown>) => this.executionCompleted$.next(p));
    this.executions.on('execution.failed', (p: Record<string, unknown>) => this.executionFailed$.next(p));
    this.approvals.on('approval.requested', (p: Record<string, unknown>) => this.approvalRequested$.next(p));
    this.approvals.on('approval.decided', (p: Record<string, unknown>) => this.approvalDecided$.next(p));
    this.approvals.on('approval.expired', (p: Record<string, unknown>) => this.approvalExpired$.next(p));
    const doc = (p: DocumentStatusEvent) => this.documentStatus$.next(p);
    this.notifications.on('document.status_changed', doc);
    this.notifications.on('document.ingestion_completed', doc);
    this.notifications.on('document.ingestion_failed', doc);
    this.notifications.on('execution.completed', (p: Record<string, unknown>) => this.executionCompleted$.next(p));
    this.notifications.on('execution.failed', (p: Record<string, unknown>) => this.executionFailed$.next(p));

    try {
      await Promise.all([
        this.executions.start(),
        this.approvals.start(),
        this.notifications.start(),
      ]);
      this.connected.set(true);
    } catch {
      // SignalR is a notification channel, never the system of record:
      // the app works with REST polling/refresh if hubs are unreachable.
      this.connected.set(false);
    }
  }

  async stop(): Promise<void> {
    this.started = false;
    this.connected.set(false);
    await Promise.all([
      this.executions?.stop().catch(() => undefined),
      this.approvals?.stop().catch(() => undefined),
      this.notifications?.stop().catch(() => undefined),
    ]);
  }

  async joinExecution(executionId: string): Promise<void> {
    try {
      await this.executions?.invoke('join_execution', { executionId });
    } catch {
      // Server returns execution_not_found for cross-org ids; detail page shows 404 via REST anyway.
    }
  }

  async leaveExecution(executionId: string): Promise<void> {
    try {
      await this.executions?.invoke('leave_execution', { executionId });
    } catch {
      /* ignore */
    }
  }

  private build(url: string, options: signalR.IHttpConnectionOptions): signalR.HubConnection {
    const conn = new signalR.HubConnectionBuilder()
      .withUrl(url, options)
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
      .build();
    conn.onreconnected(() => this.connected.set(true));
    conn.onclose(() => this.connected.set(false));
    return conn;
  }
}
