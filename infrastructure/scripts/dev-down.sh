#!/usr/bin/env bash
# NEXUS AI — stop the local Phase 2 stack.
# Usage:
#   infrastructure/scripts/dev-down.sh            # stop containers, keep data volumes
#   infrastructure/scripts/dev-down.sh --volumes  # stop containers AND delete data volumes
# WARNING: --volumes deletes all local data (database, Redis, RabbitMQ,
# Qdrant, Ollama models). See docs/runbooks/local-development.md.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
cd "$REPO_ROOT"

if [[ "${1:-}" == "--volumes" ]]; then
  echo "NEXUS AI — stopping stack and REMOVING data volumes (all local data will be deleted)..."
  docker compose down -v
else
  if [[ -n "${1:-}" ]]; then
    echo "Usage: dev-down.sh [--volumes]" >&2
    exit 1
  fi
  echo "NEXUS AI — stopping stack (data volumes kept)..."
  docker compose down
fi
echo "Stack stopped."
