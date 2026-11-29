# NEXUS AI — stop the local Phase 3 stack (Windows PowerShell version).
# Usage:
#   .\infrastructure\scripts\dev-down.ps1            # stop containers, keep data volumes
#   .\infrastructure\scripts\dev-down.ps1 -Volumes   # stop containers AND delete data volumes
# Does EXACTLY what infrastructure/scripts/dev-down.sh does
# (the .sh spelling is --volumes; PowerShell uses -Volumes).
# WARNING: -Volumes deletes all local data (database, Redis, RabbitMQ,
# Qdrant, Ollama models). See docs/runbooks/local-development.md.
# The .sh files are for Git Bash / WSL / Linux; this .ps1 is for PowerShell.

param(
    [switch]$Volumes
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Resolve-Path (Join-Path $ScriptDir "..\..")
Set-Location $RepoRoot

if ($Volumes) {
    Write-Host "NEXUS AI — stopping stack and REMOVING data volumes (all local data will be deleted)..."
    docker compose down -v
} else {
    Write-Host "NEXUS AI — stopping stack (data volumes kept)..."
    docker compose down
}
Write-Host "Stack stopped."
