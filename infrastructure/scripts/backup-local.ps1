# NEXUS AI — local backup (Phase 8). PowerShell equivalent of backup-local.sh.
#
# Backs up the three things that cannot be rebuilt from the repo:
#   1. SQL Server database NexusDb  -> NexusDb-<timestamp>.bak
#   2. Qdrant snapshots (online API) -> knowledge_chunks + memories
#   3. Uploaded knowledge files (knowledge-data volume) -> tar.gz
#
# NOT backed up (rebuildable / ephemeral, by design):
#   Redis (cache), RabbitMQ (in-flight messages only — the outbox table
#   lives in SQL Server and IS backed up), Ollama models (re-pull with
#   infrastructure/scripts/seed-ollama.ps1), source code (git).
#
# Usage (from the repo root, Docker Desktop running, stack up):
#   .\infrastructure\scripts\backup-local.ps1 [-OutputDir <path>]
#   Default output dir: <repo>\backups\<YYYYMMDD-HHMMSS>\
# Requires: docker, curl (Windows 10+ ships curl.exe).
# Reads NEXUS_SA_PASSWORD from .env (repo root) or infrastructure/env/.env.
#
# Restore: see docs/runbooks/operations.md § Backup & restore.
# The restore has NOT been rehearsed live in this VM (no Docker here);
# the rehearsal is a device step — see the runbook checklist.
param(
    [string]$OutputDir = ""
)

$ErrorActionPreference = "Stop"
$Root = (Get-Item $PSScriptRoot).Parent.Parent.FullName
Set-Location $Root

$Timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
if (-not $OutputDir) { $OutputDir = Join-Path $Root "backups\$Timestamp" }
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

# --- SA password -----------------------------------------------------------
$SaPassword = $env:NEXUS_SA_PASSWORD
foreach ($candidate in @("$Root\.env", "$Root\infrastructure\env\.env")) {
    if (-not $SaPassword -and (Test-Path $candidate)) {
        $line = Get-Content $candidate | Where-Object { $_ -match '^NEXUS_SA_PASSWORD=' } | Select-Object -First 1
        if ($line) { $SaPassword = ($line -split '=', 2)[1].Trim() }
    }
}
if (-not $SaPassword) {
    Write-Error "NEXUS_SA_PASSWORD is not set (checked environment, .env and infrastructure/env/.env)."
    exit 1
}

$running = docker ps --format "{{.Names}}"
foreach ($container in @("nexus-sqlserver", "nexus-qdrant", "nexus-api")) {
    if ($running -notcontains $container) {
        Write-Error "Container $container is not running. Start the stack first (dev-up.ps1)."
        exit 1
    }
}

Write-Host "Backing up to $OutputDir"

# --- 1. SQL Server ----------------------------------------------------------
Write-Host "[1/3] SQL Server: BACKUP DATABASE NexusDb ..."
docker exec nexus-sqlserver mkdir -p /var/opt/mssql/backup
docker exec nexus-sqlserver /opt/mssql-tools18/bin/sqlcmd `
    -S localhost -U sa -P $SaPassword -C -Q `
    "BACKUP DATABASE [NexusDb] TO DISK = N'/var/opt/mssql/backup/NexusDb-$Timestamp.bak' WITH INIT, COMPRESSION, STATS = 10"
docker cp "nexus-sqlserver:/var/opt/mssql/backup/NexusDb-$Timestamp.bak" "$OutputDir\NexusDb-$Timestamp.bak"

# --- 2. Qdrant snapshots (online, no downtime) ------------------------------
Write-Host "[2/3] Qdrant: snapshots for knowledge_chunks + memories ..."
foreach ($collection in @("knowledge_chunks", "memories")) {
    $created = curl.exe -sf -X POST "http://127.0.0.1:6333/collections/$collection/snapshots"
    if ($created -match '"name"\s*:\s*"([^"]+)"') { $snapshot = $Matches[1] }
    else {
        Write-Error "Could not create a snapshot for collection $collection."
        exit 1
    }
    curl.exe -sf -o "$OutputDir\qdrant-$collection-$Timestamp.snapshot" `
        "http://127.0.0.1:6333/collections/$collection/snapshots/$snapshot"
    Write-Host "  $collection -> qdrant-$collection-$Timestamp.snapshot"
}

# --- 3. Uploaded knowledge files --------------------------------------------
Write-Host "[3/3] Knowledge files (knowledge-data volume) ..."
docker run --rm --volumes-from nexus-api -v "${OutputDir}:/out" alpine `
    tar czf "/out/knowledge-files-$Timestamp.tar.gz" -C /app/data/knowledge .

Write-Host ""
Write-Host "Backup complete:"
Get-ChildItem $OutputDir | Format-Table Name, Length
Write-Host ""
Write-Host "Keep this folder somewhere safe (it contains the database backup)."
Write-Host "Restore procedure: docs/runbooks/operations.md § Backup & restore."
