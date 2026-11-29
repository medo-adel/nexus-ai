-- NEXUS AI — local SQL Server init (Phase 2).
-- Local only. No users, no logins, no secrets in this file.
-- Idempotent: creates the NexusDb database only if it does not exist.
-- NOTE: the SQL Server container image does NOT auto-run scripts from a
-- mounted folder, so this file is NOT executed by `docker compose up`.
-- Run it manually (see docs/runbooks/local-development.md) or rely on
-- the EF Core migrations that arrive in Phase 3.
USE master;
GO
IF NOT EXISTS (SELECT 1 FROM sys.databases WHERE name = N'NexusDb')
BEGIN
    CREATE DATABASE NexusDb;
END;
GO
