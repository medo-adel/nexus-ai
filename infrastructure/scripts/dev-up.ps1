# NEXUS AI — start the local Phase 3 stack (Windows PowerShell version).
# Usage: .\infrastructure\scripts\dev-up.ps1
# Does EXACTLY what infrastructure/scripts/dev-up.sh does:
# checks that .env exists at the repo root and NEXUS_SA_PASSWORD is set,
# then runs `docker compose up -d --build`.
# The .sh files are for Git Bash / WSL / Linux; this .ps1 is for PowerShell.

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Resolve-Path (Join-Path $ScriptDir "..\..")
Set-Location $RepoRoot

Write-Host "NEXUS AI — starting local stack..."

if (-not (Test-Path ".env")) {
    Write-Error ".env not found at $RepoRoot\.env"
    Write-Error "Copy the example and edit the SA password first:"
    Write-Error "  Copy-Item infrastructure\env\.env.example .env"
    exit 1
}

# Read NEXUS_SA_PASSWORD from .env (docker compose reads .env itself for
# the actual values; this check only mirrors the .sh guard).
$SaPassword = $null
foreach ($line in (Get-Content ".env")) {
    if ($line -match '^\s*NEXUS_SA_PASSWORD\s*=\s*(.+?)\s*$') {
        $SaPassword = $Matches[1].Trim('"').Trim("'")
    }
}

if ([string]::IsNullOrWhiteSpace($SaPassword)) {
    Write-Error "NEXUS_SA_PASSWORD is not set in .env"
    Write-Error "Set a strong password in .env (see infrastructure\env\.env.example)."
    exit 1
}

Write-Host "Starting services with docker compose up -d --build..."
docker compose up -d --build
Write-Host "Stack started. Check health with: docker compose ps"
Write-Host "Verify each service per docs\runbooks\local-development.md"
