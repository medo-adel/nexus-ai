#!/usr/bin/env bash
# NEXUS AI — local backup (Phase 8).
#
# Backs up the three things that cannot be rebuilt from the repo:
#   1. SQL Server database NexusDb  -> NexusDb-<timestamp>.bak
#   2. Qdrant snapshots (online API) -> knowledge_chunks + memories
#   3. Uploaded knowledge files (knowledge-data volume) -> tar.gz
#
# NOT backed up (rebuildable / ephemeral, by design):
#   Redis (cache), RabbitMQ (in-flight messages only — the outbox table
#   lives in SQL Server and IS backed up), Ollama models (re-pull with
#   infrastructure/scripts/seed-ollama.sh), source code (git).
#
# Usage (from the repo root, Docker Desktop running, stack up):
#   bash infrastructure/scripts/backup-local.sh [output-dir]
#   Default output dir: <repo>/backups/<YYYYMMDD-HHMMSS>/
# Requires: docker, curl, jq (optional — used only to pretty-print).
# Reads NEXUS_SA_PASSWORD from .env (repo root) or infrastructure/env/.env.
#
# Restore: see docs/runbooks/operations.md § Backup & restore.
# The restore has NOT been rehearsed live in this VM (no Docker here);
# the rehearsal is a device step — see the runbook checklist.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"

OUT="${1:-$ROOT/backups/$(date +%Y%m%d-%H%M%S)}"
mkdir -p "$OUT"

# --- SA password -----------------------------------------------------------
if [ -f "$ROOT/.env" ]; then
  # shellcheck disable=SC1091
  set -a; . "$ROOT/.env"; set +a
elif [ -f "$ROOT/infrastructure/env/.env" ]; then
  set -a; . "$ROOT/infrastructure/env/.env"; set +a
fi
if [ -z "${NEXUS_SA_PASSWORD:-}" ]; then
  echo "ERROR: NEXUS_SA_PASSWORD is not set (checked .env and infrastructure/env/.env)." >&2
  exit 1
fi

for container in nexus-sqlserver nexus-qdrant nexus-api; do
  if ! docker ps --format '{{.Names}}' | grep -qx "$container"; then
    echo "ERROR: container $container is not running. Start the stack first (dev-up.sh)." >&2
    exit 1
  fi
done

TS="$(date +%Y%m%d-%H%M%S)"
echo "Backing up to $OUT"

# --- 1. SQL Server ----------------------------------------------------------
echo "[1/3] SQL Server: BACKUP DATABASE NexusDb ..."
docker exec nexus-sqlserver mkdir -p /var/opt/mssql/backup
docker exec nexus-sqlserver /opt/mssql-tools18/bin/sqlcmd \
  -S localhost -U sa -P "$NEXUS_SA_PASSWORD" -C -Q \
  "BACKUP DATABASE [NexusDb] TO DISK = N'/var/opt/mssql/backup/NexusDb-$TS.bak' WITH INIT, COMPRESSION, STATS = 10"
docker cp "nexus-sqlserver:/var/opt/mssql/backup/NexusDb-$TS.bak" "$OUT/NexusDb-$TS.bak"

# --- 2. Qdrant snapshots (online, no downtime) ------------------------------
echo "[2/3] Qdrant: snapshots for knowledge_chunks + memories ..."
for collection in knowledge_chunks memories; do
  snapshot="$(curl -sf -X POST "http://127.0.0.1:6333/collections/$collection/snapshots" \
    | sed -n 's/.*"name"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | head -n 1)"
  if [ -z "$snapshot" ]; then
    echo "ERROR: could not create a snapshot for collection $collection." >&2
    exit 1
  fi
  curl -sf -o "$OUT/qdrant-$collection-$TS.snapshot" \
    "http://127.0.0.1:6333/collections/$collection/snapshots/$snapshot"
  echo "  $collection -> qdrant-$collection-$TS.snapshot"
done

# --- 3. Uploaded knowledge files --------------------------------------------
echo "[3/3] Knowledge files (knowledge-data volume) ..."
docker run --rm --volumes-from nexus-api -v "$OUT:/out" alpine \
  tar czf "/out/knowledge-files-$TS.tar.gz" -C /app/data/knowledge .

echo
echo "Backup complete:"
ls -lh "$OUT"
echo
echo "Keep this folder somewhere safe (it contains the database backup)."
echo "Restore procedure: docs/runbooks/operations.md § Backup & restore."
