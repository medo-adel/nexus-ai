# NEXUS AI

NEXUS AI is a multi-tenant SaaS platform that sells AI-powered tools to other companies: each tenant company gets its own isolated workspace where AI agents can search the web, read email, and query databases (read-only) on its behalf, grounded in that tenant's own documents via retrieval (RAG) and driven by local large language models (Ollama) — with Arabic and English as a language setting.

Architecture in two lines: a .NET 10 API (`backend/`) owns tenants, auth, and orchestration; a Python AI service (`ai-service/`) owns LLM/RAG work over Ollama and Qdrant, with Redis and RabbitMQ for caching and messaging — all behind an Angular portal (`frontend/`), orchestrated locally by Docker Compose.

## Prerequisites

- Docker (with Compose v2) — for the full local stack
- .NET 10 SDK — for running/building the API outside Docker
- Python 3.12 — for the AI service outside Docker
- Node 24 — for the Angular portal

## Quick start (local development)

```bash
cp infrastructure/env/.env.example .env
# Edit .env: set NEXUS_SA_PASSWORD to a strong password (required).
infrastructure/scripts/dev-up.sh
infrastructure/scripts/seed-ollama.sh
```

Then verify each service per the runbook:
[`docs/runbooks/local-development.md`](docs/runbooks/local-development.md).

## Documentation

- [`docs/README.md`](docs/README.md) — documentation index
- [`docs/runbooks/local-development.md`](docs/runbooks/local-development.md) — start/stop/reset, health checks, troubleshooting
- [`docs/handover/phase2.md`](docs/handover/phase2.md) — Phase 2 handover: what was built, what was verified here, and what must be verified on your device

## What is NOT built yet

Phase 2 is infrastructure and skeletons only. Not built yet:

- Auth / JWT, multi-tenancy enforcement
- Agents, tools (Web Search, Email, Database), RAG / Qdrant collections
- Workflows, approvals
- Frontend screens (the portal is a skeleton with one placeholder route)
- CI/CD, production deployment, TLS / domain

See `docs/roadmap/01-phased-plan.md` for the phase plan.
