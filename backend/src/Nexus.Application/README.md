# Nexus.Application — Phase 2 skeleton

Application layer (Clean Architecture): CQRS with MediatR, DTOs, FluentValidation.

**Phase 2 status: skeleton only — no handlers yet.**

- The project references MediatR and FluentValidation so Phase 3+ handlers
  and validators have their packages in place.
- There are **no** commands, queries, handlers, DTOs, validators, pipeline
  behaviours, or interfaces in this project yet. Those arrive in Phase 3+
  (Identity / Multi-Tenancy first), one bounded context at a time.
- This project references `Nexus.Domain` only. It must never reference
  `Nexus.Api` or `Nexus.Infrastructure`.
