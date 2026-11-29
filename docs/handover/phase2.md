# NEXUS AI — Phase 2 Handover (Infrastructure / Foundation)

> **Fix 2026-11-29 (after Mohamed's first `dotnet build` on his device):** the build failed with 30× CS0246 `[Fact]`/`FactAttribute` not found — the 3 test files used `[Fact]`/`Assert` without `using Xunit;` (`ImplicitUsings` does not include xUnit). Fixed by adding `using Xunit;` to `HealthEndpointTests.cs` and both `SkeletonTests.cs` files. Also bumped OpenTelemetry.* 1.11.0 → 1.11.2 in `Nexus.Api.csproj` to clear the NU1902 warnings (OpenTelemetry.Api 1.11.1, GHSA-8785-wc3w-h8q6 / GHSA-g94r-2vxg-569j, fixed in 1.11.2). Neither fix was build-verified in this VM (no .NET SDK here) — re-run `dotnet build` + `dotnet test` on Mohamed's device to confirm.
>
> **Status:** Phase 2 build complete in this workspace. **Nothing in this document claims the stack was run end-to-end here.**
>
> **Environment this was built in:** a Linux VM with **no Docker and no .NET SDK** (`dotnet --version` and `docker --version` both not found). Python 3.12.3 and Node 24.22.1 exist. Anything that needed Docker or the .NET SDK is listed in §3 as **NOT verified here** and must be verified on Mohamed's actual device — Phase 2 exit criteria require verification on his hardware, because Ollama performance depends on it.
>
> **Phase 1 docs were not rewritten.** The only new file under `docs/` from the builders is `docs/runbooks/local-development.md`; this handover and `docs/decisions/ADR-009.md` are the other two additions.

---

## (a) What was created — file by file

Repo root: `~/workspace/nexus-ai/`. 85 files total at handover time: 18 Phase 1 docs + 67 Phase 2 files (listed below).

### Repo root (5)

| File | What it is |
|---|---|
| `README.md` | Repo readme: what NEXUS AI is, prerequisites, quick start, runbook links, "What is NOT built yet" |
| `docker-compose.yml` | All 8 services (see §a.4) |
| `docker-compose.override.yml` | Local-only live-reload mounts; marked never-for-production |
| `.gitignore` | .NET / Python / Node / Docker ignores; `.env` never committed |
| `.editorconfig` | C# / Python / TypeScript formatting |

### Backend — .NET 10 skeleton (23 files, `backend/`)

| File | What it is |
|---|---|
| `Nexus.sln` | Solution: 4 src projects + 3 test projects |
| `src/Nexus.Api/Nexus.Api.csproj` | `Microsoft.NET.Sdk.Web`, net10.0; refs Application + Infrastructure; Serilog.AspNetCore 9.0.0, Serilog.Sinks.Console 6.0.0, OpenTelemetry.* 1.11.0 |
| `src/Nexus.Api/Program.cs` | Serilog structured console logging, OpenTelemetry → console exporter only, correlation-ID middleware, exception middleware, minimal-API `/health` + `/ready`; listens on `http://+:5000` unless `ASPNETCORE_URLS` is set |
| `src/Nexus.Api/Middleware/CorrelationIdMiddleware.cs` | Keeps a supplied valid UUID `X-Correlation-Id`, else generates one; echoes it on the response; puts it in Serilog `LogContext` |
| `src/Nexus.Api/Middleware/ExceptionMiddleware.cs` | Exceptions → HTTP 500 error envelope (`internal_error`, no internal details leaked); full exception logged server-side only |
| `src/Nexus.Api/Health/DependencyHealth.cs` | Health-report builders (pure, unit-testable) |
| `src/Nexus.Api/Health/HealthEndpoints.cs` | `/health` (liveness, always 200) and `/ready` (probes SQL Server, Redis, RabbitMQ by TCP; Qdrant `/healthz`, Ollama `/api/tags`, AI service `/health` by HTTP; 2 s timeout each; never hardcodes healthy). Rule: healthy → 200; degraded (some `unknown`, none unhealthy) → 200; any unhealthy → 503 |
| `src/Nexus.Api/appsettings.json`, `appsettings.Development.json` | Non-secret defaults only; canonical `NEXUS_*` names |
| `src/Nexus.Api/Properties/launchSettings.json` | `http://localhost:5000` |
| `src/Nexus.Application/Nexus.Application.csproj` + `README.md` | MediatR 12.5.0 + FluentValidation 11.11.0 only; README states skeleton, no handlers yet |
| `src/Nexus.Domain/Nexus.Domain.csproj` + `README.md` | No dependencies; README states no entities yet |
| `src/Nexus.Infrastructure/Nexus.Infrastructure.csproj` + `README.md` | Refs Application + Domain; README states no persistence/messaging yet |
| `tests/Nexus.Api.Tests/Nexus.Api.Tests.csproj`, `HealthEndpointTests.cs` | xUnit; **13 real tests** of the pure health builders (liveness shape, readiness healthy/degraded/unhealthy + 200/503 mapping, never-hardcodes-healthy, connection-string parsing, error-envelope shape, correlation-ID keep/generate). No live server or dependencies needed |
| `tests/Nexus.Application.Tests/`, `tests/Nexus.Domain.Tests/` | Empty xUnit skeleton projects, one trivial labelled skeleton test each |
| `backend/README.md` | Build/run instructions, expected container entrypoint `dotnet Nexus.Api.dll`, what is NOT built, not-verified warning |

**Not created (by design):** no controllers, no DbContext, no migrations, no EF Core queries, no JWT/auth, no SignalR hubs, no MediatR handlers, no multi-tenancy, no Dockerfile in `backend/` (it lives in `infrastructure/docker/`).

### AI service — Python FastAPI skeleton (15 files, `ai-service/`)

| File | What it is |
|---|---|
| `pyproject.toml` | Project `nexus-ai-service`, `requires-python >=3.12`, ruff + pytest config |
| `.env.example` | All 9 canonical `NEXUS_*` vars, no secrets |
| `README.md` | Run instructions, env table, entrypoint `uvicorn app.main:app --host 0.0.0.0 --port 8000`, what is NOT built |
| `app/main.py` | FastAPI app factory, structlog setup, correlation-ID middleware, global exception handlers returning the .NET error envelope, root `GET /` → `{"service":"nexus-ai-service","version":"0.1.0","status":"ok"}` |
| `app/config.py` | Pydantic `BaseSettings`, `env_prefix="NEXUS_"`, all vars with locked defaults, `model_dump_safe()` helper |
| `app/api/schemas.py` | `HealthResponse`, `DependencyCheck`, `ReadinessResponse`, `ErrorResponse`/`ErrorBody` |
| `app/api/routes/health.py` | `GET /health` (liveness, no probes); `GET /ready` probes Ollama `/api/tags`, Qdrant `/healthz`, .NET `/health`, 2 s timeout each; 200/`healthy` only if ALL healthy, else 503/`degraded`; never hardcoded |
| `app/llm/provider.py` | `LLMProvider` protocol (`generate`/`embed`), result dataclasses (token counts `None` when the provider does not report them — never invented), `LLMUnavailableError` |
| `app/llm/ollama.py` | Real Ollama implementation via httpx (`POST /api/generate` stream:false, `POST /api/embed`); model from call arg or config; timeout from config; transport/non-2xx → `LLMUnavailableError`, never a fake success; `trust_env=False` (see ADR-009 §3) |
| `app/llm/models.py` | `resolve_model(role, config)` — every role maps to the configured generation model for now; the per-role override seam for Phase 4 |
| `app/__init__.py`, `app/api/__init__.py`, `app/api/routes/__init__.py`, `app/llm/__init__.py` | Package markers |
| `tests/test_health.py` | pytest + TestClient, **8 tests**, no live dependencies required |

**Not created (by design):** no Dockerfile in `ai-service/` (it lives in `infrastructure/docker/`), no agents, no LangGraph, no RAG, no tools, no memory, no RabbitMQ consumer, no Qdrant writes, no JWT/auth.

### Frontend — Angular skeleton (10 files, `frontend/`)

`package.json` (Angular `^20.0.0`, `ng serve --port 4200`), `angular.json` (project `nexus-portal`, dev port 4200), `tsconfig.json`, `src/main.ts`, `src/index.html`, `src/styles.scss` (placeholder theme tokens; dark/light arrive Phase 7), `src/app/app.component.ts` (standalone, title signal, "NEXUS AI — Phase 2 skeleton", no API calls), `src/app/app.routes.ts` (one route), `src/app/app.config.ts` (provideRouter + provideHttpClient, no interceptors), `frontend/README.md`. No business screens, no auth, no API calls.

### Infrastructure + Compose (11 files, `infrastructure/`)

| File | What it is |
|---|---|
| `docker/api.Dockerfile` | .NET 10 multi-stage SDK → runtime; build context `backend/`; `dotnet Nexus.Api.dll`, port 5000 |
| `docker/ai-service.Dockerfile` | Python 3.12-slim; `pip install .` from `pyproject.toml`; `uvicorn app.main:app --host 0.0.0.0 --port 8000` |
| `docker/frontend.Dockerfile` | Node 24-alpine **dev image only** (`npm start` / ng serve 4200) |
| `docker/sqlserver/init/01-create-database.sql` | Idempotent `IF NOT EXISTS CREATE DATABASE NexusDb`; **not auto-run** (see ADR-009 §2) |
| `docker/qdrant/config.yaml` | Minimal local config; collection schema is Phase 5 |
| `docker/rabbitmq/rabbitmq.conf` | Minimal local config; defaults kept; management UI local-only |
| `env/.env.example` | Every canonical `NEXUS_*` var + `NEXUS_SQLSERVER_CONNECTION` (local non-Docker equivalent); SA password only as placeholder `ChangeMe_Strong_Password_123!` with MUST CHANGE comments |
| `scripts/dev-up.sh` | Checks `.env` + `NEXUS_SA_PASSWORD`, then `docker compose up -d --build` |
| `scripts/dev-down.sh` | `docker compose down`, `--volumes` option documented |
| `scripts/seed-ollama.sh` | `ollama pull nomic-embed-text:latest`, then `ollama pull qwen2.5-coder:7b`, then `ollama list` |
| `infrastructure/README.md` | What `infrastructure/` holds; secrets live in env only |

**Not created (by design):** no `backup-local.sh` (Phase 8), no CI/CD, no TLS/domain.

### Docs added in Phase 2 (3 files)

| File | What it is |
|---|---|
| `docs/runbooks/local-development.md` | Start/stop/reset (incl. `docker compose down -v` data-loss warning), `docker compose logs -f <service>`, per-service verify commands, troubleshooting table |
| `docs/decisions/ADR-009.md` | Phase 2 decisions: readiness semantics, SQL init manual, httpx `trust_env=False`, compose health gating, localhost-only bindings, RabbitMQ image |
| `docs/handover/phase2.md` | This file |

### Shared conventions (implemented once, as required)

- **Ports:** SQL Server 1433, Redis 6379, RabbitMQ 5672/15672, Qdrant 6333/6334, Ollama 11434, .NET API 5000, AI service 8000, Angular 4200 — all Compose mappings bound to `127.0.0.1` only.
- **Compose services:** `sqlserver`, `redis`, `rabbitmq`, `qdrant`, `ollama`, `api`, `ai-service`, `frontend`; one network `nexus-net`; volumes `sqlserver-data`, `redis-data`, `rabbitmq-data`, `qdrant-data`, `ollama-data`. `api` waits for sqlserver/redis/rabbitmq/qdrant/ollama healthy; `ai-service` waits for ollama/qdrant/redis/rabbitmq healthy; `frontend` waits for `api` started.
- **Env vars (canonical, identical everywhere):** `NEXUS_ENVIRONMENT`, `NEXUS_API_URL`, `NEXUS_AI_SERVICE_URL`, `NEXUS_OLLAMA_URL`, `NEXUS_OLLAMA_GENERATION_MODEL=qwen2.5-coder:7b`, `NEXUS_OLLAMA_EMBEDDING_MODEL=nomic-embed-text:latest`, `NEXUS_OLLAMA_TIMEOUT_SECONDS=120`, `NEXUS_QDRANT_URL`, `NEXUS_REDIS_CONNECTION`, `NEXUS_RABBITMQ_HOST`, `NEXUS_RABBITMQ_PORT`, `NEXUS_RABBITMQ_USERNAME`, `NEXUS_RABBITMQ_PASSWORD`, `NEXUS_SA_PASSWORD` (required, no default — compose fails with a clear message if unset), `NEXUS_LOG_LEVEL`, plus `ConnectionStrings__NexusDb` (ASP.NET convention, set by Compose) and `NEXUS_SQLSERVER_CONNECTION` (local non-Docker equivalent). No JWT/auth vars exist anywhere in Phase 2.
- **Error envelope:** `{"error":{"code","message","details","traceId","timestamp"}}` on both services; success responses are not wrapped.
- **Correlation ID:** `X-Correlation-Id` accepted/propagated/generated on both services, in logs and health responses.
- **Secrets:** env only. A secret scan of the repo found no hardcoded secret values — only env-var names and the documented placeholder in `.env.example`.

---

## (b) What was VERIFIED in this VM — exact commands and results

| # | Command | Result |
|---|---|---|
| 1 | `python3 -c "yaml.safe_load(...)"` on `docker-compose.yml` and `docker-compose.override.yml` | OK — 8 services, network `nexus-net`, 5 volumes; ports/healthchecks/depends_on match spec |
| 2 | `python3 -m json.tool` on `frontend/package.json`, `angular.json`, `tsconfig.json`, `backend/.../appsettings.json`, `appsettings.Development.json` | All OK |
| 3 | `python3 -m py_compile` on all 12 Python source files | OK |
| 4 | `python3 -m venv /tmp/nexus-venv && /tmp/nexus-venv/bin/pip install -e "/home/hatch/workspace/nexus-ai/ai-service[dev]"` | **Success.** Pinned versions verified against PyPI: fastapi 0.115.6, uvicorn 0.34.0, pydantic 2.10.4, pydantic-settings 2.7.0, httpx 0.28.1, structlog 25.4.0, pytest 8.3.4, ruff 0.9.2 |
| 5 | `/tmp/nexus-venv/bin/python -m pytest -q` (re-run by the coordinator in this VM) | **8 passed** in 0.89 s (incl. `/ready` degraded assertion and config model-swap test) |
| 6 | `ruff check app tests` | All checks passed |
| 7 | Live uvicorn smoke test: `uvicorn app.main:app --host 127.0.0.1 --port 8000`, then `curl` `/`, `/health`, `/ready`, `/nope` | `/` → 200 identity; `/health` with `X-Correlation-Id: smoke-123` → 200, echoed header and body; **`/ready` → HTTP 503 `{"status":"degraded", dependencies all unhealthy (ConnectError)}` — honestly degraded with Ollama/Qdrant/.NET absent, never healthy**; `/nope` → 404 in the error envelope with `traceId` |
| 8 | `bash -n` on all 3 scripts in `infrastructure/scripts/` | All OK; scripts are executable |
| 9 | Python `xml.etree` parse on all 7 `.csproj` files | All well-formed XML |
| 10 | Brace/paren/bracket balance on all 8 `.cs` files (string/comment-aware check) | OK × 8 |
| 11 | Secret scan (`grep` for password/API-key/secret/token values) | No hardcoded secret values found |
| 12 | `grep -rhoE "NEXUS_[A-Z_]+"` across code/compose/env files | 15 canonical names, consistent everywhere; no invented names |
| 13 | Port check on `docker-compose.yml` | All 10 mappings are `127.0.0.1:<host>:<container>` |
| 14 | File-tree check (`find . -type f`) | 83 source files at verification time (before ADR-009 + this handover were added); Phase 1 docs untouched — 18 files, plus the new runbook |

**One real bug found and fixed during verification:** the first pytest run failed 2 `/ready` tests with `httpx.InvalidURL: Invalid port: ':1]'` — this VM's `NO_PROXY` contains bracketed IPv6 entries that httpx 0.28.1's proxy-env parsing chokes on. Fix: all httpx clients use `trust_env=False`, and `_probe` catches non-`HTTPError` exceptions as `unhealthy` instead of letting `/ready` return 500. After the fix, all 8 tests pass. (Recorded in ADR-009 §3.)

**Cleanup done by the coordinator:** the Python verification left 17 regenerable artifact files in the repo (`__pycache__` / `.pytest_cache`). They were deleted (`.gitignore` already covers them); the tree is back to source files only.

---

## (c) What was NOT verified here — MUST be verified on Mohamed's device

Run these on the device, in order. Do not mark Phase 2 done until each step passes.

### C1. .NET build and tests (needs .NET 10 SDK)

```bash
cd ~/workspace/nexus-ai/backend
dotnet restore
dotnet build Nexus.sln
dotnet test Nexus.sln
```

Expected: build succeeds; **13 Api tests + 2 skeleton tests pass**. If a NuGet version fails to restore (Serilog.AspNetCore 9.0.0, Serilog.Sinks.Console 6.0.0, OpenTelemetry.* 1.11.0, MediatR 12.5.0, FluentValidation 11.11.0, xunit 2.9.2 — **all unverified** in this VM), pin the version that does restore and record the change in ADR-009's file or a new ADR.

### C2. .NET run outside Docker

```bash
dotnet run --project src/Nexus.Api
curl -i http://localhost:5000/health
curl -i http://localhost:5000/ready
```

Expected: `/health` → 200 `{"status":"healthy","service":"nexus-api",...}` with an echoed correlation ID. `/ready` → **503 with all checks `unhealthy` when no dependencies are running — that is correct behaviour, not a bug**; 200 only when the dependencies are genuinely up.

### C3. Full stack up (needs Docker + Compose v2)

```bash
cd ~/workspace/nexus-ai
cp infrastructure/env/.env.example .env
# Edit .env: set NEXUS_SA_PASSWORD to a strong password (required).
infrastructure/scripts/dev-up.sh
docker compose ps
```

Expected: every service shows healthy (frontend shows running — it has no healthcheck). If any service is unhealthy, follow `docs/runbooks/local-development.md` troubleshooting; do not remove health gates to force it up.

### C4. Per-service health checks (after C3)

```bash
curl http://localhost:5000/health && curl http://localhost:5000/ready
curl http://localhost:8000/health && curl http://localhost:8000/ready
curl http://localhost:6333/healthz
curl http://localhost:11434/api/tags
# SQL Server: docker compose exec sqlserver /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$NEXUS_SA_PASSWORD" -Q "SELECT 1" -C
#   (fall back to /opt/mssql-tools/bin/sqlcmd if the 18 path does not exist)
docker compose exec redis redis-cli ping        # expect PONG
# RabbitMQ UI: http://localhost:15672 (guest / guest, local dev only)
# Frontend: http://localhost:4200 renders "NEXUS AI — Phase 2 skeleton"
```

Expected: `/ready` on both services returns **200/`healthy` only when all dependencies are genuinely up**. `/healthz` and `/api/tags` return 200. SQL Server returns `1`. Redis returns `PONG`.

### C5. Ollama models + live LLM smoke calls

```bash
infrastructure/scripts/seed-ollama.sh
ollama list
```

Expected: `ollama list` shows `nomic-embed-text:latest` and `qwen2.5-coder:7b`. Then, from a Python REPL/script (no route calls the provider yet in Phase 2), exercise `OllamaProvider` from `ai-service/app/llm/ollama.py`: one embedding call through `nomic-embed-text:latest` and one generation call through `qwen2.5-coder:7b`, confirming a live round-trip and that the model names came from config. Log token usage if reported; record the latency — this is the first real measurement of Ollama on Mohamed's hardware.

### C6. Angular outside Docker (needs Node 24)

```bash
cd ~/workspace/nexus-ai/frontend
npm install
npm start
```

Expected: dev server on http://localhost:4200 renders the skeleton. The Angular `^20.0.0` pin is **unverified** here (`npm install` was deliberately not run); if it fails to install, pin the version that does install and record it.

### C7. Healthcheck tooling to confirm on the device

- Confirm `wget` exists in `qdrant/qdrant:latest` and `mcr.microsoft.com/dotnet/aspnet:10.0` (the Qdrant and API healthchecks use `wget --spider`). If absent, switch those two healthchecks to a tool that is present (e.g. `curl`, or a small probe) — do not just mark them healthy.
- Confirm the SQL Server SA-password behaviour on first start (password is set at first start only; a weak password requires `docker compose down -v` and retry).
- If `rabbitmq:3-management-alpine` fails to pull, switch to `rabbitmq:4-management-alpine` and record it (ADR-009 §6).

---

## (d) Deviations from Phase 1

| # | Deviation | Reason |
|---|---|---|
| 1 | **No new ADR was produced by the builders during Phase 2** (folder-structure §5 said "docs/ ADRs begin"). Closed by the coordinator: `docs/decisions/ADR-009.md` records the Phase 2 decisions. | The Phase 2 task brief listed the handover doc, not ADRs, as the deliverable; the gap was caught in verification. |
| 2 | **SQL Server init script is not auto-run** (folder-structure §5 implied `sqlserver/init/`). The file exists; it is not mounted and does not execute. | SQL Server image has no initdb mechanism; mounting it would falsely imply execution. Database creation is by Phase 3 migrations or manual run. (ADR-009 §2.) |
| 3 | **`/ready` overall status string differs between services** (`.NET`: `unhealthy` + 503; Python: `degraded` + 503 for the same condition). HTTP mapping is identical; only the word differs. | The Python service has no `unknown` state, so its "degraded" case is the unhealthy case. Cosmetic at this stage; Phase 3 must align the vocabulary (recommended mapping in ADR-009 §1). |
| 4 | **AI-service Dockerfile comment fixed** ("pyproject.toml (created in Phase 4)" → "created in Phase 2"). | The infra worker copied a wrong phase reference; corrected in verification. |
| 5 | **API Dockerfile corrected to the real backend layout** (`backend/src/Nexus.*/` instead of the assumed `backend/Nexus.Api/`). | The infra worker's first draft assumed a layout that did not exist; fixed after reading `Nexus.sln`. This is a correction, not a deviation from Phase 1 — the layout matches folder-structure §2. |
| 6 | **Frontend Dockerfile copies `package*.json`** instead of `package.json package-lock.json`. | No `package-lock.json` exists yet (created by `npm install` on the device); copying it would fail the build. |
| 7 | **RabbitMQ image is `rabbitmq:3-management-alpine`** (Phase 1 named the service, not the tag). | Standard tag, unverified against the registry here; see C7 for the fallback. |

No deviation changes a locked Phase 1 decision (models, ports, service split, multi-tenancy model, approval model). No business feature was built. No fake implementation exists: every health endpoint probes its dependencies for real, and every unverified claim is listed in §3.

---

## Phase 2 exit-criteria status

| Exit criterion (phased-plan.md) | Status |
|---|---|
| `docker compose up` brings up every service; each health endpoint returns healthy | **Not verified here** — needs C3 + C4 on Mohamed's device |
| API can reach SQL Server, Redis, RabbitMQ, Qdrant, Ollama; AI service can reach Ollama and Qdrant | **Not verified here** — needs C4 on the device (`/ready` 200 on both services) |
| Embedding call via `nomic-embed-text:latest` and generation via `qwen2.5-coder:7b` succeed locally, logged with token usage | **Not verified here** — needs C5 on the device |
| No business feature exists; skeletons only | **Verified** — file-tree + scope review in §a |
| Verified on Mohamed's actual device | **Pending** — C1–C7 above |

**Phase 2 is therefore complete as a build, but NOT yet verified as a running stack. The next step is C1–C7 on Mohamed's device; only after those pass does Phase 3 (Identity / Multi-Tenancy) start.**
