# Local development runbook (Phase 3)

How to run the NEXUS AI stack on your own machine. Everything here is
local-only: all ports bind to `127.0.0.1`, there is no TLS and no domain.

> **Windows PowerShell or Git Bash?** Mohamed runs Windows PowerShell.
> Use the `.ps1` scripts in `infrastructure/scripts/` (see
> [Windows PowerShell](#windows-powershell) below). The `.sh` scripts do
> the same things and are for Git Bash / WSL / Linux only — `.sh` files
> do NOT run in PowerShell.

## Prerequisites

Docker with Compose v2, plus (for running services outside Docker):
.NET 10 SDK, Python 3.12, Node 24.

## Start

```bash
cp infrastructure/env/.env.example .env
# Edit .env: set NEXUS_SA_PASSWORD to a strong password (required).
# Phase 3: also set NEXUS_JWT_SECRET to a long random secret (at least 32
# characters). In Development the API generates an ephemeral key and logs a
# loud warning if it is unset (tokens will NOT survive a restart).
infrastructure/scripts/dev-up.sh
infrastructure/scripts/seed-ollama.sh
```

`dev-up.sh` checks that `.env` exists and `NEXUS_SA_PASSWORD` is set,
then runs `docker compose up -d --build`. `seed-ollama.sh` pulls the two
Ollama models (`nomic-embed-text:latest`, then `qwen2.5-coder:7b`) into
the `ollama` container and runs `ollama list` to confirm.

## Windows PowerShell

The `.ps1` scripts do **exactly** what the `.sh` scripts do. Run them
from the repo root in PowerShell:

```powershell
Copy-Item infrastructure\env\.env.example .env
# Edit .env: set NEXUS_SA_PASSWORD (required) and NEXUS_JWT_SECRET (Phase 3).
.\infrastructure\scripts\dev-up.ps1
.\infrastructure\scripts\seed-ollama.ps1
```

Stop / reset / logs in PowerShell:

```powershell
.\infrastructure\scripts\dev-down.ps1            # stop, keep data
.\infrastructure\scripts\dev-down.ps1 -Volumes    # stop AND delete data
docker compose down -v                            # full wipe (same warning as below)
docker compose logs -f api
docker compose ps
```

Note the spelling: the `.sh` script takes `--volumes`; the `.ps1`
script takes `-Volumes`. PowerShell is not available in the build VM,
so the `.ps1` scripts were **not executed there** — only read for
syntax. Run them once on your device and report any error back.

## Phase 3: database + first organization (after the stack is up)

The API applies pending EF Core migrations at startup (creating the
NexusDb database when it does not exist yet) and seeds the permission
catalog (idempotent). If the startup log ever shows a migration failure
(e.g. SQL Server not reachable yet), apply them by hand instead, then
register the first organization:

```powershell
cd backend
dotnet ef database update --project src\Nexus.Api
# Register an org (creates the org + first Owner) and save the tokens:
curl.exe -s -X POST http://localhost:5000/api/v1/organizations `
  -H "Content-Type: application/json" `
  -d '{"name":"Acme","defaultLanguage":"ar","owner":{"email":"owner@acme.example","fullName":"Owner","password":"Owner1234","language":"ar"}}'
# Then log in and check your own record:
curl.exe -s -X POST http://localhost:5000/api/v1/auth/login `
  -H "Content-Type: application/json" `
  -d '{"email":"owner@acme.example","password":"Owner1234"}'
```

Full verification commands (including the cross-tenant 403 check) are in
`docs/handover/phase3.md`.

## Swagger UI (Development only)

With the API running (`dotnet run` from `backend/src/Nexus.Api`, Development
environment), open http://localhost:5000/swagger. The UI lists every
endpoint; click **Authorize** and paste the `auth.accessToken` from the
register-org or login response (Swagger adds the `Bearer ` prefix itself).
Swagger is registered only in Development — it is not served in Production.

## Stop

```bash
infrastructure/scripts/dev-down.sh            # stop, keep data
infrastructure/scripts/dev-down.sh --volumes   # stop AND delete data
```

## Reset (full wipe)

```bash
docker compose down -v
```

> **Data-loss warning:** `docker compose down -v` deletes ALL local data:
> the NexusDb database, Redis data, RabbitMQ data, Qdrant collections,
> and the downloaded Ollama models. You will need to re-run
> `dev-up.sh` and `seed-ollama.sh` afterwards. There is no backup in
> Phase 2 (backups arrive in Phase 8).

## Logs

```bash
docker compose logs -f <service>   # e.g. docker compose logs -f api
docker compose logs -f             # all services
docker compose ps                  # container + health status
```

## Verify each service is healthy

Run these after `dev-up.sh` (and `seed-ollama.sh` for Ollama models).
Wait for `docker compose ps` to show `(healthy)` — SQL Server in
particular takes 20–60 s on first start.

| Service | Check |
| --- | --- |
| SQL Server | `docker compose exec sqlserver /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$NEXUS_SA_PASSWORD" -C -Q "SELECT 1"` — expect `1`. (If `mssql-tools18` is absent in the image, use `/opt/mssql-tools/bin/sqlcmd` without `-C`.) Or run the init script manually: `sqlcmd -S localhost,1433 -U sa -P "<password>" -C -i infrastructure/docker/sqlserver/init/01-create-database.sql` |
| Redis | `docker compose exec redis redis-cli ping` — expect `PONG` |
| RabbitMQ | Open http://localhost:15672 (guest / guest) — management UI loads. Or `docker compose exec rabbitmq rabbitmq-diagnostics ping` |
| Qdrant | `curl http://localhost:6333/healthz` — expect `{"title":"healthz","version":"..."}` / HTTP 200 |
| Ollama | `curl http://localhost:11434/api/tags` — expect a JSON list of models. And `docker compose exec ollama ollama list` — expect `nomic-embed-text:latest` and `qwen2.5-coder:7b` after seeding |
| API | `curl http://localhost:5000/health` — expect HTTP 200 (liveness, probes nothing). `curl http://localhost:5000/ready` — expect 200 when all Phase 2 dependencies are healthy, 503 if any is unhealthy (`backend/src/Nexus.Api/Health/`) |
| AI service | `curl http://localhost:8000/health` — expect HTTP 200. `curl http://localhost:8000/ready` — probes Ollama, Qdrant and the .NET API (`ai-service/app/api/routes/health.py`) |
| Frontend | Open http://localhost:4200 — expect the "NEXUS AI — Phase 2 skeleton" page |

Note: `/health` probes nothing by design on both services; `/ready` is
the one that proves the dependencies are reachable. A 503 from `/ready`
means a dependency (not the service itself) is down — check that
dependency's row in this table first.

## Troubleshooting

| Problem | Likely cause / fix |
| --- | --- |
| `set NEXUS_SA_PASSWORD in .env` / compose refuses to start | `.env` missing or `NEXUS_SA_PASSWORD` unset. `cp infrastructure/env/.env.example .env` and set a strong password. |
| SQL Server exits / `password did not meet policy` in logs | SA password too weak (SQL Server requires length + mixed case + digits/symbols). Pick a stronger password, then `docker compose down -v` and `dev-up.sh` again (the password is set at first start only). |
| `Bind for 0.0.0.0:1433 failed: port is already allocated` (or 6379 / 5672 / 6333 / 11434 / 5000 / 8000 / 4200) | Port in use — another SQL Server / Redis / app is running on the host. Stop it, or change the host port in `docker-compose.yml` (keep it on `127.0.0.1`). |
| `sqlserver` never becomes healthy | Check `docker compose logs -f sqlserver`; first start can take a minute. If it keeps restarting, see the SA-password row above. |
| Ollama model not pulled / `ollama list` empty | Run `infrastructure/scripts/seed-ollama.sh` after the stack is up. If a pull fails, check internet access and disk space, then re-run the script (pulls resume). |
| Service shows `(unhealthy)` | Check its logs: `docker compose logs -f <service>`. For `api`/`ai-service`, check `/ready` — it names the failing dependency. |
| `api` build fails: `COPY failed: ... Nexus.Api.csproj not found` | The Dockerfile expects `backend/Nexus.sln` + `backend/src/Nexus.*/*.csproj` (verified layout). If the backend layout changed, update the `COPY` lines in `infrastructure/docker/api.Dockerfile` to match. |
| `api` build fails: `CS0246` / missing `using Xunit;` in tests | Every test file must start with `using Xunit;` — `ImplicitUsings` does NOT include xUnit (Phase 2 fix note, see `docs/handover/phase2.md`). |
| `api` starts but org creation fails / `Permission catalog seeding failed` in logs | SQL Server was not reachable when the API started. Check `docker compose ps` (sqlserver healthy?), then `docker compose restart api`. |
| `dotnet ef` fails with `NEXUS_JWT_SECRET` / missing secret | In Development the API generates an ephemeral key; `dotnet ef` does not need JWT at all. If the error is about the connection string, check `ConnectionStrings__NexusDb` / `NEXUS_SQLSERVER_CONNECTION` (see `backend/README.md`). |
| `ai-service` build fails: `pyproject.toml not found` | The Dockerfile expects `ai-service/pyproject.toml` (verified present). If the layout changed, update `infrastructure/docker/ai-service.Dockerfile` to match. |
| `frontend` build fails / `npm install` errors | Check Node 24 on the host / in the image, then `docker compose logs -f frontend`. The Angular `^20.0.0` pin is unverified on this VM — confirm `npm install` + `ng serve` on the target device. |
| Changes to code not reflected (frontend/ai-service) | The override file mounts source live; `api` mounts `backend/` read-only. Restart the service (`docker compose restart <service>`) or rebuild (`docker compose up -d --build <service>`). |
