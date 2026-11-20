# Deploy a NEW package over an existing install (elevated PowerShell, from the new package folder):
#   .\deploy\update-service.ps1
# Steps: backup DB -> stop service -> keep the current app as a rollback copy -> copy new app (config kept) ->
# apply migrations -> start -> health check. If the API is not healthy within 60 s the previous app is restored.
# (Database migrations are additive; if one ever needs undoing, restore the pre-update backup this script made.)
param(
  [string]$Root = 'C:\CarInterior',
  [string]$ServiceName = 'CarInteriorApi',
  [switch]$SkipBackup
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\common.ps1"
Assert-Admin
$pkg = Split-Path -Parent $PSScriptRoot
$log = Join-Path $Root 'logs\deploy.log'
if (-not (Test-Path (Join-Path $pkg 'app\CarInterior.Api.exe'))) { throw "Run this from the new package folder." }
$version = Get-Content -Raw (Join-Path $pkg 'VERSION.txt') -ErrorAction SilentlyContinue
Write-Log $log "Update starting: $($version -replace "`r?`n", ' | ')"

if (-not $SkipBackup) {
  & (Join-Path $PSScriptRoot 'backup.ps1') -Root $Root -Tag 'pre-update'
  if ($LASTEXITCODE -ne 0) { throw "Pre-update backup failed; not updating." }
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$rollback = Join-Path $Root "releases\app-$stamp"
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $rollback) | Out-Null

Stop-Service $ServiceName -ErrorAction SilentlyContinue
(Get-Service $ServiceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
& robocopy (Join-Path $Root 'app') $rollback /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
& robocopy (Join-Path $pkg 'app') (Join-Path $Root 'app') /MIR /XF appsettings.Production.json /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }
Copy-Item (Join-Path $pkg 'data\*') (Join-Path $Root 'data') -Force
Copy-Item (Join-Path $PSScriptRoot '*') (Join-Path $Root 'deploy') -Recurse -Force

$exe = Join-Path $Root 'app\CarInterior.Api.exe'
$ok = $true
$prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
Push-Location (Join-Path $Root 'app')
try {
  & $exe migrate 2>&1 | ForEach-Object { Write-Log $log "migrate: $_" }
  if ($LASTEXITCODE -ne 0) { $ok = $false; Write-Log $log "Migration FAILED" }
} finally { Pop-Location; $ErrorActionPreference = $prev }

if ($ok) {
  Start-Service $ServiceName
  $ok = Wait-Healthy
}

if (-not $ok) {
  Write-Log $log "Update FAILED: rolling back to the previous app ($rollback)"
  Stop-Service $ServiceName -ErrorAction SilentlyContinue
  & robocopy $rollback (Join-Path $Root 'app') /MIR /XF appsettings.Production.json /NFL /NDL /NJH /NJS /NP | Out-Null
  Start-Service $ServiceName
  if (Wait-Healthy) { Write-Log $log "Rolled back; the previous version is running." } else { Write-Log $log "ROLLBACK ALSO UNHEALTHY: check $Root\logs now." }
  exit 1
}

# Keep the last 5 rollback copies.
Get-ChildItem (Join-Path $Root 'releases') -Directory | Sort-Object Name -Descending | Select-Object -Skip 5 | Remove-Item -Recurse -Force
Write-Log $log "Update OK; API healthy."
Write-Host "If the catalog changed, press 'Sync catalog' in the panel (or run: & '$exe' import-catalog)."
