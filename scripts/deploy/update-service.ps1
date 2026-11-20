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
$releases = Join-Path $Root 'releases'
$rollback = Join-Path $releases "app-$stamp"
if (-not (Test-Path $releases)) {
  New-Item -ItemType Directory -Force -Path $releases | Out-Null
  # Old app copies: Administrators and SYSTEM only.
  & icacls $releases /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" | Out-Null
}

try {
  Stop-Service $ServiceName -ErrorAction Stop
  (Get-Service $ServiceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(90))
} catch {
  Write-Log $log "Service did not stop ($($_.Exception.Message)); nothing was changed. Starting it again."
  Start-Service $ServiceName -ErrorAction SilentlyContinue
  exit 1
}

# The rollback copy never contains the secrets file (the restore below never touches it either).
& robocopy (Join-Path $Root 'app') $rollback /MIR /XF appsettings.Production.json /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) {
  Write-Log $log "Could not make the rollback copy (robocopy $LASTEXITCODE); nothing was changed. Starting the service again."
  Start-Service $ServiceName
  exit 1
}
& robocopy (Join-Path $pkg 'app') (Join-Path $Root 'app') /MIR /XF appsettings.Production.json /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) {
  Write-Log $log "Copying the new app failed (robocopy $LASTEXITCODE): restoring the previous app."
  & robocopy $rollback (Join-Path $Root 'app') /MIR /XF appsettings.Production.json /NFL /NDL /NJH /NJS /NP | Out-Null
  Start-Service $ServiceName
  exit 1
}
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
