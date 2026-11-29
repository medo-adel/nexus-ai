# Observability — dashboards & alerts (Phase 8)

## What exists today (honest baseline)

- **Structured logs:** .NET API via Serilog (console sink only,
  `appsettings.json` Serilog section; Development = Debug, Production =
  Information). AI service via structlog (console, level from
  `NEXUS_LOG_LEVEL`). Every log line carries `CorrelationId` (the
  `X-Correlation-Id` header, echoed on responses).
- **Traces:** OpenTelemetry tracing with the **console exporter only**
  (`Program.cs`). No OTLP collector, Jaeger, or vendor backend is
  configured. Traces are visible in `docker compose logs api` — they are
  not queryable in a UI.
- **Health:** `/health` (liveness, probes nothing) and `/ready`
  (probes SQL Server, Redis, RabbitMQ, Qdrant, Ollama, AI service in
  parallel, 2s timeout each; healthy → 200, degraded → 200,
  unhealthy → 503). Compose healthchecks gate service startup on these.
- **No metrics exporter exists yet.** There is no Prometheus/OTLP
  metrics pipeline in the local Docker stack, and no dashboard backend.
  The tables below therefore define each alert as: **signal → where to
  see it today → threshold → runbook step**. Thresholds are **TBD from
  measured baselines** (see `docs/performance/baselines.md`) — no
  threshold in this file is guessed. When a metrics backend is added
  (see § "Later: metrics pipeline"), each row becomes a real alert rule
  with the threshold filled in from the baseline run.

## Dashboards (defined, not yet built)

Until a metrics backend exists, the "dashboard" is the operator
procedure in `docs/runbooks/operations.md` § "Daily health check":
`docker compose ps` + `GET /ready` + the last 50 log lines of each
service. The views below are specified so they can be built verbatim
once the pipeline lands.

### D1 — API health
- API latency (p50/p95 per route), error rate (5xx / total), 429 rate.
- Source today: Serilog request logs (status + duration are logged per
  request) and `/ready`.
- Panels: requests/min, p95 latency by route, 5xx count, 429 count.

### D2 — Executions
- Executions by status (completed/failed/cancelled/timed out),
  duration p50/p95, token usage (prompt/completion/total) per org,
  per agent type.
- Source today: `GET /api/v1/organizations/{id}/monitoring/overview`
  and `.../monitoring/executions/stats` (Phase 8, contract §14);
  execution rows in SQL Server.
- Panels: executions/min, failure rate, duration p95, tokens/min.

### D3 — Approvals
- Pending approvals (count + oldest wait), decisions/hour,
  expiries/hour, modification requests.
- Source today: monitoring overview (`approvals` block) + audit log
  (`approval.requested/approved/rejected/expired`).
- Panels: pending count, oldest pending age, expiry rate.

### D4 — Knowledge & RAG
- Documents by status (indexed/failed), chunks, ingestion failures,
  ask latency, "not found" rate (questions with no grounding).
- Source today: monitoring overview (`knowledge` block), AI-service
  structlog lines, Qdrant collection stats.

### D5 — Dependencies
- Per-dependency status + latency from `/ready` (SQL Server, Redis,
  RabbitMQ, Qdrant, Ollama, AI service); RabbitMQ queue depth
  (management API on :15672); Qdrant collection point counts.
- Panels: one row per dependency, green/amber/red from `/ready`.

### D6 — Per-organisation usage
- Executions, tokens, documents, approvals per org (from the
  monitoring overview, per org). This is the usage surface billing
  will later be built on — it is **not** billing (no pricing model).

## Alerts

Severity: **page** = stop and fix now (the product is down or data is
at risk); **ticket** = fix within a working day. Every threshold below
marked TBD is filled in only after the device baseline run — do not
invent a number to "complete" the table.

| # | Alert | Signal (source today) | Threshold | Severity | Runbook step |
|---|---|---|---|---|---|
| A1 | API down | `/ready` returns 503 or connection refused; `docker compose ps` shows api unhealthy | Any occurrence | page | operations.md § Troubleshooting → "API container unhealthy" |
| A2 | Dependency down | `/ready` `checks.<dep>` = unhealthy (SQL/Redis/RabbitMQ/Qdrant/Ollama/AI service) | Any occurrence | page | operations.md § Troubleshooting → per-dependency steps |
| A3 | API error rate high | Serilog 5xx lines in `docker compose logs api` | TBD from baseline | page | Check the failing route in logs (CorrelationId), check D5, roll back if a deploy just landed (operations.md § Rollback) |
| A4 | API latency high | Serilog request durations; p95 per route | TBD from baseline | ticket | Identify the slow route; check D5 dependency latency; check Ollama (generation is the usual slow path) |
| A5 | Rate limiting firing | Serilog `Rate limit exceeded` warnings; clients see 429 `rate_limited` | Sustained > 5 min (TBD) | ticket | Identify the IP/org; if abuse, the limit is doing its job — no action; if legitimate traffic, raise the limit in config (do not edit code) |
| A6 | Execution failures rising | Monitoring overview `executions.failed` / failure rate | TBD from baseline | ticket | Open the failed executions (steps + errorCode in the UI); common causes: Ollama down (A2), tool unavailable, approval expired |
| A7 | Approval expiring unnoticed | Audit log `approval.expired` rows; pending approvals older than the 24 h approval window | Any expiry of a business-critical approval | ticket | Contact the approver; re-request the approval (a new approval is created by re-running the step); check the approver got the notification |
| A8 | Approval wait too long | Oldest pending approval age (D3) | TBD from baseline (default watch: > 12 h) | ticket | Nudge the approver; if the approver is unavailable, an Owner can decide (single-approver default) |
| A9 | RabbitMQ queue depth growing | Management UI :15672 queue depth; `ExecutionEventConsumer` lag in logs | TBD from baseline | ticket | Check the consumer is running (`docker compose logs ai-service`); check RabbitMQ health (A2); restart the consumer service, never delete the queue |
| A10 | Qdrant / Ollama latency high | `/ready` check latency; AI-service structlog retrieval/generation timings | TBD from baseline | ticket | Check Ollama model is loaded (`ollama list`); check Qdrant disk; check concurrent load (see baselines.md concurrency notes) |
| A11 | Knowledge ingestion failing | Monitoring overview `knowledge.failed` rising; `document.ingestion_failed` SignalR/log lines | Any new failure | ticket | Open the document (error in the UI); check the file type/size; check AI-service extraction logs |
| A12 | Retention purge errors | `RetentionPurgeService` error logs; `retention.purge` audit rows missing on the expected day | Any error | ticket | Read the purge log (which entity failed); fix the cause; re-run with DryRun=false only after a backup |
| A13 | Disk filling | `docker system df`; host disk usage | > 80% (host rule, not a guess about the product) | page | Take a backup, then prune old backups; check Qdrant + SQL data growth; never delete a volume to "fix" disk |

## Verifying alerting logic (simulated failure)

Live alert firing was **not** tested in this VM (no Docker here). The
logic is verified in two cheaper ways, and the live drill is a device
step:

1. **Proven in earlier phases:** `/ready` reports `degraded` when a
   dependency is down (Phase 2/4). The endpoint is the same one A1/A2
   watch, so the signal path is proven; only the notification step
   (a human looking at it) is unproven.
2. **Unit/API evidence in Phase 8:** the monitoring health endpoint
   (`GET .../monitoring/health`, §14.5) is covered by
   `MonitoringApiTests` (shape + 200 + all six checks present);
   the rate-limit alert (A5) is covered by `RateLimitTests`
   (429 + `Retry-After: 60` + `rate_limited`).

### Induced-failure drill (device, ~15 minutes)

Run after the baseline measurement, with a backup taken first.

1. `docker compose ps` — note all healthy. `curl http://localhost:5000/ready` — note `healthy`.
2. Stop one dependency: `docker compose stop ollama`.
3. Within ~10 s: `curl http://localhost:5000/ready` must show
   `ollama: unhealthy` and overall `degraded` (HTTP 200).
   The web UI Monitoring page must show Ollama red.
4. Start it again: `docker compose start ollama`. Wait for its
   healthcheck, then `/ready` must return to `healthy`.
5. Repeat for `qdrant` (expect `qdrant: unhealthy`, RAG asks fail
   honestly with "not found"/error — never fake answers) and for
   `redis` (expect degraded; the API falls back to the in-memory
   rate-limit store — note the fallback in the log).
6. Record the outcome (time to detect, time to recover) in the
   handover notes. If any step does not behave as above, stop and
   treat it as a Phase 8 defect, not a drill failure.

## Later: metrics pipeline (not built in Phase 8)

When the deployment grows past a single local machine, add an
OpenTelemetry Collector sidecar (OTLP receiver) + a metrics backend
(Prometheus/Grafana or a vendor). The code change is small — replace
the console exporter in `Program.cs` with an OTLP exporter and add
`System.Diagnostics.Metrics` counters for: HTTP requests/duration,
executions by status, tokens, approvals pending/expired, RabbitMQ
depth (from the management API), Qdrant/Ollama latency. Do not build
it now: the local deployment has no host for it, and the dashboard
definitions above are the spec it will implement. Recorded here so
the work is not lost, not as a Phase 8 deliverable.
