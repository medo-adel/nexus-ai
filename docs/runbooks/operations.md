# Operator runbook (Phase 8)

How to run NEXUS AI in production on the local Docker deployment
(the chosen target until Mohamed decides otherwise). This is the
operations companion to `local-development.md` (developer setup) —
that file covers starting the stack for development; this file covers
keeping it running, backing it up, upgrading it, and recovering it.

> **Windows PowerShell or Git Bash?** Mohamed runs Windows PowerShell.
> Use the `.ps1` scripts in `infrastructure/scripts/`. The `.sh`
> scripts do the same things and are for Git Bash / WSL / Linux only.
> PowerShell is not available in the build VM, so the `.ps1` scripts
> were read for syntax only — run each one once on the device and
> report any error back.

## 1. Install

Prerequisites: Docker Desktop (Running — check the whale icon, or
`docker info` must succeed), Git, PowerShell.

```powershell
git clone <repo-url> nexus-ai
cd nexus-ai
Copy-Item infrastructure\env\.env.example .env
# Edit .env — REQUIRED, no defaults:
#   NEXUS_SA_PASSWORD  — strong password for SQL Server (no default anywhere)
#   NEXUS_JWT_SECRET   — long random secret, at least 32 characters
# Optional: NEXUS_ENVIRONMENT (Development default; Production for the
# production deployment — see §5)
```

## 2. Start / stop

```powershell
# Development deployment (ng serve frontend, Debug logging):
.\infrastructure\scripts\dev-up.ps1
.\infrastructure\scripts\seed-ollama.ps1

# Production deployment (nginx frontend, Information logging) — see §5:
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d --build
.\infrastructure\scripts\seed-ollama.ps1

# Stop, keep data:
.\infrastructure\scripts\dev-down.ps1
# Stop AND delete all data (irreversible — take a backup first, §3):
.\infrastructure\scripts\dev-down.ps1 -Volumes
```

## 3. Daily health check (~2 minutes)

```powershell
docker compose ps            # every service: healthy (not just "up")
curl.exe http://localhost:5000/ready   # overall: healthy; every check: healthy
curl.exe http://localhost:5000/health  # liveness: 200
```

Also open the web UI → Monitoring: the authenticated health panel
(contract §14.5) must show all six checks green, and the overview
numbers must look sane (no sudden jump in failed executions or
failed documents). If anything is not green, go to §8.

## 4. Backup & restore

### Backup

```powershell
.\infrastructure\scripts\backup-local.ps1
# Output: backups\<timestamp>\ with:
#   NexusDb-<timestamp>.bak            (SQL Server)
#   qdrant-knowledge_chunks-<ts>.snapshot
#   qdrant-memories-<ts>.snapshot
#   knowledge-files-<ts>.tar.gz        (uploaded originals)
```

Take a backup before every upgrade (§6), every rollback (§7), and
at least weekly otherwise. Copy the backup folder off the machine
(USB / another drive) — a backup on the same disk does not survive
a disk failure. The folder contains a database backup: treat it as
confidential, never email it or put it in git (`backups/` is
gitignored).

Not backed up by design: Redis (cache), RabbitMQ in-flight messages
(the outbox table lives in SQL Server and IS backed up), Ollama
models (re-pull with `seed-ollama.ps1`), source code (git).

### Restore (rehearsal required — see checklist below)

Restore to a STOPPED stack, then start it. Never restore over a
running stack.

```powershell
# 1. Stop the stack (keep volumes — the restore replaces their content).
docker compose down

# 2. SQL Server: start only sqlserver, restore the .bak, stop it.
docker compose up -d sqlserver
docker cp backups\<timestamp>\NexusDb-<ts>.bak nexus-sqlserver:/var/opt/mssql/backup/restore.bak
docker exec nexus-sqlserver /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P $env:NEXUS_SA_PASSWORD -C -Q "RESTORE DATABASE [NexusDb] FROM DISK = N'/var/opt/mssql/backup/restore.bak' WITH REPLACE"

# 3. Qdrant: start only qdrant, upload each snapshot, stop it.
docker compose up -d qdrant
curl.exe -X POST "http://127.0.0.1:6333/collections/knowledge_chunks/snapshots/upload" -F "snapshot=@backups\<timestamp>\qdrant-knowledge_chunks-<ts>.snapshot"
curl.exe -X POST "http://127.0.0.1:6333/collections/memories/snapshots/upload" -F "snapshot=@backups\<timestamp>\qdrant-memories-<ts>.snapshot"
# If the upload endpoint rejects the file on your Qdrant version, use the
# alternative: copy the .snapshot into the qdrant-data volume under
# storage/snapshots/<collection>/, then POST .../snapshots/recover.

# 4. Knowledge files: unpack into the api container's volume.
docker run --rm --volumes-from nexus-api -v "${PWD}\backups\<timestamp>:/backup" alpine tar xzf /backup/knowledge-files-<ts>.tar.gz -C /app/data/knowledge
# NOTE: step 4 needs the nexus-api container to exist (created, not
# necessarily running): run `docker compose up -d --no-start api` first
# if the container does not exist yet.

# 5. Start everything and verify (§3 + log in + open one document + run one ask).
docker compose up -d
```

### Restore rehearsal checklist (device step — NOT done live yet)

The restore procedure above was written from the backup scripts and
the Qdrant/SQL Server APIs; it was **not rehearsed live** (no Docker
in the build VM). Rehearse it once on the device before the product
carries real data:

- [ ] Backup taken with `backup-local.ps1` (note the folder + sizes).
- [ ] Stack stopped; restore steps 2–4 run without errors.
- [ ] Stack starts; §3 health check is green.
- [ ] Log in; an old organisation, user and document are present.
- [ ] Ask a question grounded in a restored document — it answers
      from the restored chunks (proves Qdrant + SQL agree).
- [ ] Run one ad-hoc execution end to end.
- [ ] Record the time the whole rehearsal took; that is the real
      recovery time. If any step failed, fix the runbook, not just
      the command.

## 5. Production vs development configuration

Production is `docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d --build`.
Passing `-f` means `docker-compose.override.yml` (dev live-reload
mounts) is NOT loaded — intentional.

| Setting | Development (`docker-compose.yml`) | Production (`+ docker-compose.prod.yml`) |
|---|---|---|
| Frontend | `node` + `ng serve` on :4200 (dev image) | multi-stage build + nginx on :80 (prod image), host port still 127.0.0.1:4200 |
| `ASPNETCORE_ENVIRONMENT` | `Development` | `Production` (reads `appsettings.Production.json`) |
| `NEXUS_ENVIRONMENT` | `Development` | `Production` |
| Serilog level | Debug | Information |
| Source mounts | `docker-compose.override.yml` live-reload mounts | none |
| Secrets | `.env` only, never in images | same — no secret is baked into any image |
| Ports | all `127.0.0.1` | all `127.0.0.1` (unchanged) |

Still missing in production (open decisions, not solved here):
no domain / TLS (do not expose port 4200 publicly without them),
no billing/pricing. The deployment target stays local Docker until
Mohamed chooses hosting.

## 6. Upgrade

1. Take a backup (§4). Note the current version (`git describe --tags`
   or the release tag).
2. `git pull` (or check out the new tag: `git checkout vX.Y.Z`).
3. Read the release notes for migration notes (a release that adds a
   migration says so).
4. `docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d --build`
   (or `dev-up.ps1` for a dev deployment).
5. Check the API log for migration lines, then run the §3 health
   check. Log in and open the Monitoring page.
6. If anything is wrong, roll back (§7) — do not "fix forward" on a
   live system without a backup.

### Migration strategy (EF Core)

- Migrations live in `backend/src/Nexus.Infrastructure/Migrations`,
  applied in order at API startup (Phase 2+ behaviour).
- Every model change ships with its migration in the same change.
  CI enforces this: the `migration-check` job generates a scratch
  migration and fails if it contains any change (model drift).
- To add a migration on the device:
  ```powershell
  cd backend
  dotnet ef migrations add <Name> --project src/Nexus.Infrastructure --startup-project src/Nexus.Api
  dotnet ef database update --project src/Nexus.Infrastructure --startup-project src/Nexus.Api
  ```
- Migrations are never edited after they have run on a real database.
  A bad migration is fixed by a NEW migration, or by rolling back
  (§7) before it ever runs in production.

## 7. Rollback

Rollback is a **documented procedure + checklist**, not a live
rehearsal: it was never run end-to-end in the build VM (no Docker),
and the first live rollback must be treated as a rehearsal (see the
checklist below).

### When to roll back

- The API does not become healthy within 5 minutes of an upgrade.
- `/ready` is unhealthy for a dependency that was healthy before.
- Logins fail, or the Monitoring page shows errors, after an upgrade.

### Procedure

1. Take a backup of the CURRENT (broken) state first — it may contain
   data created since the last backup.
2. Check out the previous version: `git checkout v<previous>` (or the
   previous commit).
3. Restore the pre-upgrade backup (§4) — this also undoes any
   migration the new version applied.
4. `docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d --build`
   (or `dev-up.ps1`).
5. Run the §3 health check, log in, and confirm the previous
   behaviour is back.

### Rollback checklist (first live use)

- [ ] Previous version tag/commit identified before the upgrade.
- [ ] Pre-upgrade backup exists and its folder is noted.
- [ ] Rollback steps run in order; every step's output noted.
- [ ] Health check green; login works; one execution runs.
- [ ] Time from "decide to roll back" to "healthy again" recorded —
      that is the real rollback time.

## 8. Troubleshooting

| Symptom | Check | Fix |
|---|---|---|
| `docker compose ps` shows a service `unhealthy` | `docker compose logs <service>` (last 50 lines) | Per-service below |
| API container unhealthy | `docker compose logs api` — look for the first error, not the last | If it cannot reach SQL Server: `docker compose ps sqlserver` (must be healthy first); check `.env` (`NEXUS_SA_PASSWORD`, `NEXUS_JWT_SECRET` set) |
| `/ready` shows `sqlserver: unhealthy` | `docker compose logs sqlserver` | SQL Server takes ~30–60 s on first start; if it never becomes healthy, check the SA password has no `$` / quote characters that break compose parsing |
| `/ready` shows `ollama: unhealthy` | `docker exec nexus-ollama ollama list` | Re-run `seed-ollama.ps1`; check disk space (models are GBs) |
| `/ready` shows `qdrant: unhealthy` | `curl.exe http://127.0.0.1:6333/healthz` | Restart qdrant; if the volume is corrupt, restore from backup (§4) |
| `/ready` shows `redis: unhealthy` | `docker compose logs redis` | Restart redis; the API falls back to the in-memory rate-limit store (note it in the log) — safe to run degraded briefly |
| `/ready` shows `ai-service: unhealthy` | `docker compose logs ai-service` | Check Ollama first (the AI service depends on it); check `NEXUS_OLLAMA_URL` |
| Login returns 429 `rate_limited` | Wait 60 s (Retry-After) | 5 logins/min per IP is the limit; repeated 429s from one IP are usually a brute-force attempt — the limit is working |
| Execution stuck `running` | Execution detail → steps; `docker compose logs ai-service` | If Ollama died mid-run, the step times out and the execution fails honestly; re-run it |
| Document stuck `processing` | AI-service logs for the document id | Check the file type/size (extraction limits are in the API contracts); re-upload |
| Approval never arrives | Approvals page → pending; audit log | Check the approver is the right user/role; the approval expires after 24 h — re-request it |
| Retention purge errors in the log | Purge log lines name the entity | Fix the cause; re-run only after a backup; the purge is disabled + dry-run by default (enable deliberately, see admin guide) |
| Disk filling up | `docker system df` | Take a backup, then prune old backups; never delete a volume to "fix" disk |

## 9. Retention purge (operator notes)

The purge is **disabled + dry-run by default** (`appsettings.json`
`Nexus:Retention`: `Enabled: false, DryRun: true, IntervalHours: 24`).
To enable it for real, set in the API environment (or
`appsettings.Production.json`):

```json
"Nexus": { "Retention": { "Enabled": true, "DryRun": false, "IntervalHours": 24 } }
```

Rules (from `docs/database/02-entities.md` §4): refresh tokens on
expiry; memberships 1 y after removal; users anonymised 30 d after
their last membership ends (never hard-deleted while audit rows
reference them); tasks/executions/approvals 2 y after completion;
knowledge versions 90 d after superseding, deleted docs 30 d after
soft delete; memories by expiry; audit logs 2 y minimum; orgs
90 d after soft delete (with all children). Enabling the purge is an
operator decision — take a backup first, watch the first run's
`retention.purge` audit row, and keep DryRun=true for one cycle to
see what WOULD be deleted.
