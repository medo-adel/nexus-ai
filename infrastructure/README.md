# NEXUS AI — infrastructure/

Local infrastructure for Phase 2: Docker Compose, Dockerfiles, service
config, environment template, and helper scripts. No business code lives
here, and nothing here is for production.

## What lives here

| Path | What it is |
| --- | --- |
| `docker/api.Dockerfile` | Multi-stage .NET API image (SDK build, ASP.NET runtime). Build context is `backend/`. |
| `docker/ai-service.Dockerfile` | Python 3.12 AI service image (`uvicorn app.main:app`). Build context is `ai-service/`. |
| `docker/frontend.Dockerfile` | Node 24 Angular **dev** image (`ng serve`). Dev only — no production stage in Phase 2. |
| `docker/sqlserver/init/01-create-database.sql` | Idempotent `CREATE DATABASE NexusDb` script for manual use (the SQL Server image does not auto-run it). |
| `docker/qdrant/config.yaml` | Minimal local Qdrant config. Collection schema is Phase 5. |
| `docker/rabbitmq/rabbitmq.conf` | Minimal local RabbitMQ config (defaults kept; management UI local-only). |
| `env/.env.example` | Template for the repo-root `.env`. Copy it, never commit a real `.env`. |
| `scripts/dev-up.sh` | Start the stack (`docker compose up -d --build`), after checking `.env` / `NEXUS_SA_PASSWORD`. |
| `scripts/dev-down.sh` | Stop the stack; `--volumes` also deletes local data. |
| `scripts/seed-ollama.sh` | Pull the two Ollama models into the `ollama` container, then `ollama list`. |

## How Compose is organised

- `docker-compose.yml` (repo root) is the single source of truth: 8 services
  (`sqlserver`, `redis`, `rabbitmq`, `qdrant`, `ollama`, `api`, `ai-service`,
  `frontend`), one network (`nexus-net`), five named volumes.
- `docker-compose.override.yml` (repo root) adds local-only live-reload
  volume mounts. Compose loads it automatically; it is never for production.
- All ports are bound to `127.0.0.1` only. Nothing is exposed beyond localhost.
- Healthchecks gate startup: `api` and `ai-service` wait for their
  dependencies to be `service_healthy`; `frontend` waits for `api` to start.

## Where secrets live

Secrets live **only in the environment** — the repo-root `.env` file, which
is gitignored and never committed. No secret is hardcoded in any file in
this folder or in `docker-compose.yml`:

- `NEXUS_SA_PASSWORD` is **required** and has **no default anywhere**.
  Compose fails with `set NEXUS_SA_PASSWORD in .env` if it is unset.
- `NEXUS_RABBITMQ_USERNAME` / `NEXUS_RABBITMQ_PASSWORD` default to
  `guest` / `guest` — a dev-only default for local RabbitMQ.
- `.env.example` shows a clearly-marked placeholder password
  (`ChangeMe_Strong_Password_123!`) with a MUST CHANGE comment.

See `docs/runbooks/local-development.md` for start/stop, verification,
and troubleshooting.
