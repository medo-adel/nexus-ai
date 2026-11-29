#!/usr/bin/env bash
# NEXUS AI — start the local Phase 2 stack.
# Usage: infrastructure/scripts/dev-up.sh
# Checks that .env exists at the repo root and NEXUS_SA_PASSWORD is set,
# then runs `docker compose up -d --build`.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
cd "$REPO_ROOT"

echo "NEXUS AI — starting local stack..."

if [[ ! -f .env ]]; then
  echo "ERROR: .env not found at $REPO_ROOT/.env" >&2
  echo "Copy the example and edit the SA password first:" >&2
  echo "  cp infrastructure/env/.env.example .env" >&2
  exit 1
fi

# shellcheck disable=SC1091
set -a
source .env
set +a

if [[ -z "${NEXUS_SA_PASSWORD:-}" ]]; then
  echo "ERROR: NEXUS_SA_PASSWORD is not set in .env" >&2
  echo "Set a strong password in .env (see infrastructure/env/.env.example)." >&2
  exit 1
fi

echo "Starting services with docker compose up -d --build..."
docker compose up -d --build
echo "Stack started. Check health with: docker compose ps"
echo "Verify each service per docs/runbooks/local-development.md"
