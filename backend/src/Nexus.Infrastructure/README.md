# Nexus.Infrastructure — Phase 2 skeleton

Infrastructure layer (Clean Architecture): implements the interfaces defined
in `Nexus.Application` — persistence, messaging, AI-service client, cache,
logging, telemetry.

**Phase 2 status: skeleton only — no persistence / messaging yet.**

- There is **no DbContext, no EF Core, no migrations, no repositories,
  no RabbitMQ publisher/consumer, no Redis client, no AI-service client,
  and no JWT code** in this project yet.
- Persistence (EF Core + SQL Server) arrives in Phase 3; messaging, cache,
  and the AI-service client arrive in their own phases.
- This project references `Nexus.Application` and `Nexus.Domain` only.
