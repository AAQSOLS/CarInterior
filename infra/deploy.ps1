<#
.SYNOPSIS
    Automated deployment and rollback script for CarInterior on Windows Dev Server.
.DESCRIPTION
    Runs on the Windows Dev Server directly or via GitHub Actions Self-Hosted Runner.
    Maintains project isolation (-p carinterior), writes deployment history, and verifies health.
#>
[CmdletBinding()]
param(
    [string]$DeployRoot = "C:\Dev-Sites\carinterior",
    [string]$ImageTag = "dev",
    [string]$RepoOwner = "aaqsols",
    [int]$Port = 3004,
    [string]$RollbackToTag = "",
    [switch]$SkipVerification = $false,
    [string]$GitHubToken = "",
    [string]$CommitSha = ""
)

$ErrorActionPreference = "Stop"

Write-Host "==============================================================================" -ForegroundColor Cyan
Write-Host "    CarInterior - Dedicated Dev Server Deployment Automation                  " -ForegroundColor Cyan
Write-Host "==============================================================================" -ForegroundColor Cyan

if (-not [string]::IsNullOrWhiteSpace($RollbackToTag)) {
    Write-Host "`n[ROLLBACK MODE] Rolling back to previous image tag: $RollbackToTag" -ForegroundColor Magenta
    $ImageTag = $RollbackToTag
}

# 1. Verify Docker Engine availability
Write-Host "`n[1/5] Checking Docker Engine on Windows Server..." -ForegroundColor Yellow
try {
    $dockerInfo = docker info --format '{{.OperatingSystem}}' 2>$null
    if (-not $dockerInfo) { throw "Docker engine is not responding." }
    Write-Host "  [OK] Docker Engine is running ($dockerInfo)." -ForegroundColor Green
} catch {
    throw "Docker is not running or not accessible. Ensure Docker Desktop is running."
}

# 2. Stage Deployment Directory and Compose File
Write-Host "`n[2/5] Staging deployment files at: $DeployRoot..." -ForegroundColor Yellow
if (-not (Test-Path $DeployRoot)) {
    New-Item -ItemType Directory -Path $DeployRoot -Force | Out-Null
}

$composeDest = Join-Path $DeployRoot "docker-compose.yml"
$repoRoot = $null
try { $repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..") -ErrorAction SilentlyContinue } catch {}
$composeSource = if ($repoRoot) { Join-Path $repoRoot "infra\docker-compose.yml" } else { "" }

if ($repoRoot -and (Test-Path $composeSource)) {
    Copy-Item -Path $composeSource -Destination $composeDest -Force
} else {
    Write-Host "  Fetching latest docker-compose.yml from repository API..." -ForegroundColor Yellow
    $headers = @{ "Accept" = "application/vnd.github.raw" }
    if (-not [string]::IsNullOrWhiteSpace($GitHubToken)) {
        $headers["Authorization"] = "token $GitHubToken"
    }
    $ref = if (-not [string]::IsNullOrWhiteSpace($CommitSha)) { $CommitSha } else { "main" }
    Invoke-WebRequest -Uri "https://api.github.com/repos/$RepoOwner/CarInterior/contents/infra/docker-compose.yml?ref=$ref" -Headers $headers -OutFile $composeDest -UseBasicParsing
}

# 3. Write environment configuration (.env)
Write-Host "`n[3/5] Staging environment configuration (.env)..." -ForegroundColor Yellow
$repoLower = $RepoOwner.ToLowerInvariant()
$envPath = Join-Path $DeployRoot ".env"

$imageTagApi = "ghcr.io/$repoLower/carinterior-api:$ImageTag"
$imageTagWeb = "ghcr.io/$repoLower/carinterior-web:$ImageTag"

# Keep the database password from the existing .env: the Postgres volume was initialised with it, and a new one
# would lock the API out. On a fresh server generate a random one. The password never lives in the repository.
$dbPassword = ""
if (Test-Path $envPath) {
    $line = Get-Content -Path $envPath | Where-Object { $_ -match '^\s*CARINTERIOR_DB_PASSWORD=' } | Select-Object -First 1
    if ($line) { $dbPassword = ($line -replace '^\s*CARINTERIOR_DB_PASSWORD=', '').Trim() }
}
if ([string]::IsNullOrWhiteSpace($dbPassword)) {
    $bytes = New-Object byte[] 24
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $dbPassword = ([Convert]::ToBase64String($bytes)) -replace '[+/=]', 'x'
    Write-Host "  Generated a new database password (stored only in $envPath)." -ForegroundColor Yellow
}

$envContent = @"
IMAGE_TAG_API=$imageTagApi
IMAGE_TAG_WEB=$imageTagWeb
PORT=$Port
CARINTERIOR_DB_PASSWORD=$dbPassword
"@
# No BOM: with one, docker compose misreads the first key (IMAGE_TAG_API).
[System.IO.File]::WriteAllText($envPath, $envContent, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "  [OK] Staged .env at $envPath." -ForegroundColor Green

# 4. Pull and Start (Strictly Scoped by Project Name)
Write-Host "`n[4/5] Pulling and launching containers..." -ForegroundColor Yellow
Set-Location $DeployRoot

# Explicitly scoped pull
& docker compose -p carinterior pull
if ($LASTEXITCODE -ne 0) {
    Write-Warning "Failed to pull image from GHCR. Checking if a local image already exists..."
}

# Explicitly scoped start without unbounded --remove-orphans
& docker compose -p carinterior up -d
if ($LASTEXITCODE -ne 0) {
    throw "Failed to start carinterior containers via docker compose."
}

# Safe image pruning (only dangling images, no volumes)
Write-Host "  Pruning dangling images..." -ForegroundColor Gray
& docker image prune -f | Out-Null

# Record deployment history for rollback reference
$historyFile = Join-Path $DeployRoot "deployment-history.json"
$record = [pscustomobject]@{
    DeployedAt      = (Get-Date).ToString("o")
    CommitSha       = $CommitSha
    ImageTag        = $ImageTag
    Port            = $Port
    Status          = "Running"
    RollbackCommand = "& `"$DeployRoot\deploy.ps1`" -RollbackToTag $ImageTag"
}

$history = @()
if (Test-Path $historyFile) {
    try {
        $history = @(Get-Content -Path $historyFile -Raw | ConvertFrom-Json)
    } catch {
        $history = @()
    }
}
$history += $record
$history | ConvertTo-Json -Depth 5 | Set-Content -Path $historyFile -Encoding UTF8
Write-Host "  [OK] Updated deployment history at $historyFile." -ForegroundColor Green

# 5. Endpoint Health Verification
if (-not $SkipVerification) {
    Write-Host "`n[5/5] Verifying application health on http://localhost:$Port/health..." -ForegroundColor Yellow
    $healthy = $false
    for ($i = 1; $i -le 30; $i++) {
        try {
            $resp = Invoke-WebRequest -Uri "http://localhost:$Port/health" -UseBasicParsing -TimeoutSec 5
            if ($resp.StatusCode -eq 200) {
                Write-Host "  [OK] Web health check passed on attempt $($i) (HTTP 200)." -ForegroundColor Green
                $healthy = $true
                break
            }
        } catch {
            Write-Host "  Attempt $($i)/30: Containers starting up..." -ForegroundColor Gray
            Start-Sleep -Seconds 3
        }
    }

    if (-not $healthy) {
        Write-Host "`n---- Container Logs (Recent) ----" -ForegroundColor Red
        & docker logs --tail 50 carinterior-web
        & docker logs --tail 50 carinterior-api
        throw "Health check failed after 30 attempts on http://localhost:$Port/health."
    }
} else {
    Write-Host "`n[5/5] Verification skipped per request." -ForegroundColor Gray
}

Write-Host "`n==============================================================================" -ForegroundColor Green
Write-Host "  CarInterior is successfully deployed and running on port $Port!" -ForegroundColor Green
Write-Host "  Public Domain: https://carinterior.aaqtechnologies.com" -ForegroundColor Green
Write-Host "==============================================================================" -ForegroundColor Green
