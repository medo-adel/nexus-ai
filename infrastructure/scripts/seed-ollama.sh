#!/usr/bin/env bash
# NEXUS AI — pull the Ollama models used by NEXUS AI (Phase 2).
# Usage: infrastructure/scripts/seed-ollama.sh
# Run AFTER the stack is up (dev-up.sh). Pulls the embedding model first,
# then the generation model, then lists installed models to confirm.
# Models: nomic-embed-text:latest, qwen2.5-coder:7b (local Ollama, already
# on Mohamed's device — this just makes sure the container has them too).
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
cd "$REPO_ROOT"

echo "NEXUS AI — pulling Ollama models into the ollama container..."

echo "Pulling embedding model: nomic-embed-text:latest"
docker compose exec ollama ollama pull nomic-embed-text:latest

echo "Pulling generation model: qwen2.5-coder:7b"
docker compose exec ollama ollama pull qwen2.5-coder:7b

echo "Installed models:"
docker compose exec ollama ollama list
echo "Ollama seeding done."
