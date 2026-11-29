# NEXUS AI — pull the Ollama models used by NEXUS AI (Windows PowerShell version).
# Usage: .\infrastructure\scripts\seed-ollama.ps1
# Does EXACTLY what infrastructure/scripts/seed-ollama.sh does:
# run AFTER the stack is up (dev-up.ps1). Pulls the embedding model first,
# then the generation model, then lists installed models to confirm.
# Models: nomic-embed-text:latest, qwen2.5-coder:7b (local Ollama, already
# on Mohamed's device — this just makes sure the container has them too).
# The .sh files are for Git Bash / WSL / Linux; this .ps1 is for PowerShell.

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Resolve-Path (Join-Path $ScriptDir "..\..")
Set-Location $RepoRoot

Write-Host "NEXUS AI — pulling Ollama models into the ollama container..."

Write-Host "Pulling embedding model: nomic-embed-text:latest"
docker compose exec ollama ollama pull nomic-embed-text:latest

Write-Host "Pulling generation model: qwen2.5-coder:7b"
docker compose exec ollama ollama pull qwen2.5-coder:7b

Write-Host "Installed models:"
docker compose exec ollama ollama list
Write-Host "Ollama seeding done."
