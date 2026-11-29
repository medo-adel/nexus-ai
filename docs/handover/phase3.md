# Phase 3 handover — Identity / Multi-Tenancy

Date: 2026-11-29. Builder: subagent (Phase 3 only — no Phases 4–8 work).
Scope: auth (JWT + refresh rotation), RBAC/permissions, multi-tenancy
(EF Core global query filters), audit logs, rate limiting, language
resolution, PowerShell scripts. The ai-service is unchanged.

## Files created / changed

### Domain — `backend/src/Nexus.Domain/` (10 new files)
- `Common/AuditableEntity.cs` — `BaseEntity`, `AuditableEntity`.
- `Identity/User.cs`, `Identity/RefreshToken.cs`,
  `Identity/PasswordResetToken.cs` (new entity — see deviations).
- `Organizations/Organization.cs`, `Organizations/OrganizationMembership.cs`.
- `Authorization/Role.cs`, `Authorization/Permission.cs`,
  `Authorization/RolePermission.cs`, `Authorization/UserRole.cs`,
  `Authorization/PermissionCatalog.cs` (4 roles + full permission catalog).
- `Monitoring/AuditLog.cs`.

### Application — `backend/src/Nexus.Application/` (23 new files, 1 edited)
- `Common/Interfaces/` (7): `ICurrentTenant`, `IRepository`,
  `ITokenServices`, `IPasswordHasherService`, `IAuditLogWriter`,
  `IRateLimitStore`, `ILanguageResolver`.
- `Common/Models/Result.cs`, `Common/Models/PagedResult.cs`
  (pageSize clamps to 100).
- `Common/Behaviours/PipelineBehaviours.cs` (validation + logging).
- `Common/Helpers/Helpers.cs` (`SlugHelper`, `PasswordPolicy`),
  `Common/Helpers/HashHelper.cs` (SHA-256 hex).
- `Common/Services/OrgAccessService.cs` — the ONE named ADR-002 rule-4
  bypass (unfiltered repos with explicit org+user predicates).
- `Identity/`: `DTOs/AuthDtos.cs`, `Commands/LoginCommand.cs`,
  `Commands/RefreshLogoutCommands.cs`, `Commands/PasswordCommands.cs`,
  `Queries/GetCurrentUserQuery.cs`.
- `Organizations/`: `DTOs/OrganizationDtos.cs`,
  `OrganizationMapper.cs`, `Commands/CreateOrganizationCommand.cs`,
  `Commands/UpdateDeleteOrganizationCommands.cs`,
  `Queries/GetOrganizationQuery.cs`.
- `Organizations/Users/`: `DTOs/InvitationDto.cs`,
  `Commands/RoleAssignmentHelper.cs`, `Commands/InviteUserCommand.cs`,
  `Commands/UpdateDeleteAssignUserCommands.cs`,
  `Queries/UserQueries.cs`.
- `Authorization/DTOs/RoleDtos.cs`, `Authorization/Queries/ListRolesQuery.cs`.
- Edited: `Nexus.Application.csproj` — added
  `FluentValidation.DependencyInjectionExtensions` 11.11.0 (UNVERIFIED).

### Infrastructure — `backend/src/Nexus.Infrastructure/` (16 new files, 1 edited)
- `Nexus.Infrastructure.csproj` (rewritten): FrameworkReference
  `Microsoft.AspNetCore.App`; packages `Microsoft.EntityFrameworkCore`
  10.0.0, `Microsoft.EntityFrameworkCore.SqlServer` 10.0.0,
  `Microsoft.AspNetCore.Identity` 10.0.0, `StackExchange.Redis` 2.8.16
  (all UNVERIFIED).
- `Persistence/NexusDbContext.cs` (global query filters, fail-closed),
  `Persistence/NexusDbContextFactory.cs` (design-time),
  `Persistence/EfRepository.cs`,
  `Persistence/Configurations/` (3 files, one `IEntityTypeConfiguration`
  per entity), `Persistence/Seed/PermissionSeed.cs` (runtime seeding,
  deterministic GUIDs), `Persistence/Migrations/20261129_InitialIdentity.cs`
  (**hand-written**), `Persistence/Migrations/NexusDbContextModelSnapshot.cs`
  (**hand-written, best-effort**).
- `Identity/JwtOptions.cs` (incl. `JwtClaimNames`), `Identity/JwtTokenService.cs`, `Identity/RefreshTokenService.cs`,
  `Identity/PasswordHasherService.cs`, `Identity/CurrentTenant.cs`.
- `Monitoring/AuditLogWriter.cs`, `Cache/Stores.cs` (Redis + labelled
  in-memory fallbacks), `DependencyInjection.cs`.

### API — `backend/src/Nexus.Api/` (8 new files, 3 edited)
- `Controllers/V1/ApiControllerBase.cs`, `AuthController.cs`,
  `OrganizationsController.cs`, `UsersController.cs`,
  `RolesController.cs`.
- `Middleware/TenantMiddleware.cs`, `Middleware/RateLimitMiddleware.cs`
  (edited `Middleware/ExceptionMiddleware.cs` — validation → 400
  `validation_failed` with per-field details).
- `Authorization/PermissionAuthorization.cs`,
  `Services/LanguageResolver.cs`.
- Edited: `Nexus.Api.csproj` — added
  `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.0,
  `Microsoft.EntityFrameworkCore.Design` 10.0.0 (PrivateAssets=all),
  `FluentValidation` 11.11.0 (all UNVERIFIED); kept Serilog 9.0.0 +
  OpenTelemetry 1.11.2. `Program.cs` (rewritten — see below),
  `appsettings.json` (added `Nexus:Jwt` + `Nexus:RateLimits`, no secret).

`Program.cs` keeps: Serilog, OpenTelemetry console exporter,
CorrelationId + Exception middleware, `/health` + `/ready`, `http://+:5000`.
Adds: `AddNexusInfrastructure`, MediatR (Application assembly +
Validation/Logging behaviours), `AddValidatorsFromAssembly`, JWT bearer
auth (issuer/audience/signing key from `JwtOptions`,
`RoleClaimType="role"`, `NameClaimType="email"`, auth failures return
the §3.5 error envelope), one authorization policy per permission code,
controllers with camelCase JSON, middleware order CorrelationId →
Exception → RateLimit → Authentication → TenantMiddleware →
Authorization → MapControllers + MapHealthEndpoints, permission seeding
at startup (try/catch — logs a warning, does not crash, so `/health`
still answers), `public partial class Program {}` for
`WebApplicationFactory` tests. Development without `NEXUS_JWT_SECRET`
generates an ephemeral key and logs a loud warning.

### Tests — `backend/tests/` (2 new projects, 2 new files in old projects)
- `Nexus.Infrastructure.Tests/` (new): `TestDb.cs` (helper),
  `TenantIsolationTests.cs` (9), `RefreshTokenRotationTests.cs` (7),
  `AuditLogTests.cs` (3). Uses the EF Core InMemory provider.
- `Nexus.Security.Tests/` (new): `NexusApiFactory.cs`,
  `ApiSecurityTests.cs` (13) — real API in-process via
  `WebApplicationFactory<Program>`, in-memory DB. Login rate limit is
  raised to 100/min **in the test factory only** so the tests do not
  429 themselves.
- `Nexus.Domain.Tests/RefreshTokenTests.cs` (4),
  `Nexus.Domain.Tests/PermissionCatalogTests.cs` (6).
- `Nexus.Application.Tests/ValidatorsTests.cs` (6).
- Total: **63 `[Fact]` tests** (15 Phase 2, untouched + 48 new).
  Every new test file starts with `using Xunit;`.
- `backend/Nexus.sln` — both new projects added.

### Scripts / config / docs
- `infrastructure/scripts/dev-up.ps1`, `dev-down.ps1`,
  `seed-ollama.ps1` — exact mirrors of the `.sh` files (`.sh` kept).
  **PowerShell is not available in this VM — the `.ps1` files were NOT
  executed here; only read for syntax.**
- `docker-compose.yml` — `api` service passes
  `NEXUS_JWT_SECRET: ${NEXUS_JWT_SECRET:-}` through.
- `infrastructure/env/.env.example` — added `NEXUS_JWT_SECRET`
  (placeholder, MUST CHANGE).
- `docs/runbooks/local-development.md` — PowerShell section + Phase 3
  migration/first-org section + 2 troubleshooting rows.
- `backend/README.md` — rewritten for Phase 3.
- This file. **Not edited:** `docs/roadmap/01-phased-plan.md`
  (coordinator owns the Phase 3 exit-criteria status line), all other
  Phase 1 docs, ai-service, frontend.

## What was verified HERE (this VM: no Docker, no .NET SDK)

Exact commands (run from `~/workspace/nexus-ai` unless noted) and
their results:

```bash
# 1. All .csproj files parse as well-formed XML
python3 -c "
import glob, xml.etree.ElementTree as ET
for f in sorted(glob.glob('backend/**/*.csproj', recursive=True)):
    ET.parse(f)
print('all csproj OK')"
# RESULT: "csproj XML: 9 files OK" (4 src + 5 test projects)

# 2. Brace/paren/bracket balance on every .cs file (Python checker that
#    strips // and /* */ comments, regular/verbatim/interpolated string
#    literals and char literals before counting)
# RESULT: "brace/paren/bracket balance: 85 .cs files checked — all balanced"

# 3. No hardcoded secrets
grep -rn -E 'Secret\s*=\s*"[^"]{8,}"|Password\s*=\s*"[^"]{8,}"|AKIA[0-9A-Z]{16}|BEGIN [A-Z ]*PRIVATE KEY' \
  backend/src backend/tests --include="*.cs" --include="*.csproj" --include="*.json"
# RESULT: exactly ONE match — a dummy test-only JWT secret in
#   backend/tests/Nexus.Infrastructure.Tests/AuditLogTests.cs
#   ("test-secret-that-is-at-least-32-chars-long-0123456789"), used only
#   to construct JwtTokenService in a test. No production credential
#   anywhere; only environment-variable names.

# 4. Env-name consistency
grep -rho "NEXUS_[A-Z_]*" backend/src infrastructure/env/.env.example docker-compose.yml | sort | uniq -c
# RESULT: one consistent set — NEXUS_JWT_SECRET (14), NEXUS_AI_SERVICE_URL,
#   NEXUS_SA_PASSWORD, NEXUS_REDIS_CONNECTION, NEXUS_ENVIRONMENT,
#   NEXUS_API_URL, NEXUS_SQLSERVER_CONNECTION, NEXUS_RABBITMQ_HOST,
#   NEXUS_QDRANT_URL, NEXUS_OLLAMA_URL, NEXUS_RABBITMQ_USERNAME,
#   NEXUS_RABBITMQ_PASSWORD, NEXUS_RABBITMQ_PORT,
#   NEXUS_OLLAMA_TIMEOUT_SECONDS, NEXUS_OLLAMA_GENERATION_MODEL,
#   NEXUS_OLLAMA_EMBEDDING_MODEL, NEXUS_LOG_LEVEL, plus test-only
#   NEXUS_TEST_USE_INMEMORY_DB / NEXUS_TEST_DB_NAME. No stray names.

# 5. File tree vs folder-structure §5 Phase 3 rows
find backend/src backend/tests -type f | sort
# RESULT: all §5 Phase 3 rows exist — backend/src/.../Identity/,
#   Organizations/, Authorization/, EF Core DbContext + migrations,
#   JWT/refresh services, Nexus.Security.Tests isolation tests.
#   Extra (recorded as deviation 13 below): Nexus.Infrastructure.Tests
#   (repository-level isolation tests) and Monitoring/ + Cache/ folders
#   (audit writer, rate-limit stores) — both inside the Phase 3 scope.
```

What the checks cover: `.csproj` XML well-formedness, `.cs` brace
balance, no hardcoded secret values (only env-var names + one dummy
test secret), env-name consistency, file tree vs the Phase 1
folder-structure §5 Phase 3 rows. What they do NOT cover: compilation,
tests, migrations, Docker, live SQL Server — none of that can run in
this VM.

## What MUST be verified on Mohamed's device (exact PowerShell commands)

Run from the repo root in PowerShell (Docker Desktop must be running):

```powershell
# 1. Restore + build + test (expect: 63 tests pass)
cd backend
dotnet restore
dotnet build Nexus.sln
dotnet test Nexus.sln

# 2. Apply the migration (hand-written — verify it applies cleanly)
dotnet ef database update --project src\Nexus.Api

# 3. Confirm the hand-written model snapshot matches the model:
#    an empty migration add must report no model changes.
dotnet ef migrations add VerifyPhase3Snapshot --project src\Nexus.Api
#    Expected: "No changes were made" (or equivalent). If it scaffolds
#    changes, the snapshot drifted: run `dotnet ef migrations remove`,
#    fix the snapshot, and re-check. Do NOT leave the Verify migration
#    in the repo if it is empty.

# 4. Start the stack
cd ..
.\infrastructure\scripts\dev-up.ps1
.\infrastructure\scripts\seed-ollama.ps1
docker compose ps   # expect all services (healthy)

# 5. Register an org + log in + refresh (save the tokens)
curl.exe -s -X POST http://localhost:5000/api/v1/organizations `
  -H "Content-Type: application/json" `
  -d '{"name":"Acme","defaultLanguage":"ar","owner":{"email":"owner@acme.example","fullName":"Owner","password":"Owner1234","language":"ar"}}}'
curl.exe -s -X POST http://localhost:5000/api/v1/auth/login `
  -H "Content-Type: application/json" `
  -d '{"email":"owner@acme.example","password":"Owner1234"}'
# Refresh (use the refreshToken from login; expect 200 + a NEW refresh token):
curl.exe -s -X POST http://localhost:5000/api/v1/auth/refresh `
  -H "Content-Type: application/json" `
  -d '{"refreshToken":"<refreshToken>"}'
# Re-using the OLD refresh token must now return 401 refresh_token_invalid.

# 6. Cross-tenant check (the Phase 3 exit criterion):
#    register a second org, then GET its org/users with org A's token.
#    Expect 403 {"error":{"code":"forbidden",...}} — NEVER 404.
curl.exe -s http://localhost:5000/api/v1/organizations/<orgB-id> `
  -H "Authorization: Bearer <orgA-accessToken>"

# 7. Health
curl.exe -i http://localhost:5000/health   # expect 200
curl.exe -i http://localhost:5000/ready    # expect 200 or 503 per dependency state
```

If `dotnet restore` fails on a package version, pin that package to the
version that actually restores and update the UNVERIFIED comments in the
`.csproj` files. If any test fails, read the failure first — the
isolation tests are designed to fail if a query filter was removed or
if the EF Core InMemory provider behaves differently from SQL Server
for `FindAsync` under a filter (the critical assertions use LINQ
`FirstOrDefaultAsync`/`ListAsync`, not `FindAsync`, for that reason).

## Deviations from Phase 1 (with reasons)

1. **PascalCase DB naming** (`Organizations`, `OrganizationId`,
   `CreatedAt`) instead of the ERD's snake_case. Folder-structure §4
   uses PascalCase; the task brief directed using the doc entity names
   + `OrganizationId` columns. Recorded in the DbContext comment.
2. **Org DELETE is a soft delete** (IsDeleted + `PendingDeletion` +
   memberships/roles removed), not the "destructive and irreversible"
   delete of §5.5 — to match 02-entities.md §4 (90-day retention, then
   an audited purge; the purge job is Phase 8).
3. **`PasswordResetToken` table added** — not in the Phase 1 docs.
   Hashed token, 1-hour expiry, single-use.
4. **Login accepts an optional `organizationId`** (additive) so a user
   with several orgs can pick one; omitted → their default org.
5. **Password policy decided (Phase 1 open item §18.3):** minimum 8
   characters, at least 1 letter + 1 digit.
6. **Invite expiry 7 days** (Phase 3 decision). Invited new users get
   an unusable random password and set a real one via password-reset
   once the accept flow exists (Phase 7).
7. **PATCH org settings: `defaultAgentModel` is accepted but NOT
   persisted** (no agent-config storage until Phase 4);
   `approvalExpiryHours` is not accepted (locked at 24).
8. **Idempotency replay returns fresh tokens**, not the byte-identical
   original response (tokens expire; replay returns the same org/user
   with new tokens).
9. **Permission seeding is runtime** (`SeedPermissionsAsync` at startup
   + test setup), not `HasData`, to avoid baking 45 literal GUIDs into
   the hand-written migration.
10. **Migration + ModelSnapshot are hand-written** (no .NET SDK in this
    VM) — must be verified on-device (step 3 above).
11. **`/ready` vocabulary already aligned on the .NET side**
    (healthy/degraded/unhealthy; healthy→200, degraded→200,
    unhealthy→503). The Python ai-service side is unchanged in Phase 3
    — its wording alignment is still open.
12. **Viewer lacks `users.read`** (per §5.8) — Viewer may read only
    their own user record; the users list requires `users.read`.
13. **Extra test project + folders vs folder-structure §5:** §5 lists
    only `Nexus.Security.Tests` for Phase 3; I also created
    `Nexus.Infrastructure.Tests` (repository-level isolation/rotation/
    audit tests belong there, API-level tests in Security.Tests) and
    `Monitoring/` + `Cache/` folders (audit writer, rate-limit stores)
    — both inside the Phase 3 scope, recorded here per §5's own rule.

## Open issues

- **Forgot-password email delivery:** the endpoint stores a hashed
  1-hour reset token and returns the documented 202 shape, but sends
  NO email — no provider is chosen (README open question 7).
- **Invitation accept flow:** no endpoint in the v1 contract (Phase 7).
  Tests seed members directly for that reason.
- **List-users join is in-memory** (membership → user → role) — fine
  for early org sizes; revisit if orgs grow large.
- **All new NuGet versions are UNVERIFIED** (see below) — confirm via
  `dotnet restore` on-device.
- **PowerShell scripts not executed here** (no PowerShell in this VM).
- **`/ready` Python-side vocabulary** not aligned (ai-service
  unchanged).

## NuGet versions used but NOT confirmed (flagged UNVERIFIED in code)

- Microsoft.EntityFrameworkCore 10.0.0,
  Microsoft.EntityFrameworkCore.SqlServer 10.0.0,
  Microsoft.EntityFrameworkCore.Design 10.0.0,
  Microsoft.EntityFrameworkCore.InMemory 10.0.0 (tests),
  Microsoft.AspNetCore.Authentication.JwtBearer 10.0.0,
  Microsoft.AspNetCore.Identity 10.0.0,
  Microsoft.AspNetCore.Mvc.Testing 10.0.0 (tests),
  StackExchange.Redis 2.8.16,
  FluentValidation.DependencyInjectionExtensions 11.11.0,
  Microsoft.Extensions.Options 10.0.0 (Infrastructure tests).
- Already-known-good (Phase 2): Serilog 9.0.0, OpenTelemetry.* 1.11.2,
  MediatR 12.5.0, FluentValidation 11.11.0, xunit 2.9.2,
  Microsoft.NET.Test.Sdk 17.11.0, xunit.runner.visualstudio 2.8.2.
