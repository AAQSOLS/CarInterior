# FIRST install on the Windows server (elevated PowerShell), from the unzipped package folder:
#   .\deploy\install-service.ps1
# Creates C:\CarInterior\{app,data,logs,keys,backups,config,deploy}, installs the API as an auto-start Windows service
# running as the low-privilege virtual account "NT SERVICE\CarInteriorApi" (spec section 2), with restart-on-failure.
# It does NOT start the service until the database is set up (setup-database.ps1) and the config has no placeholders.
param(
  [string]$Root = 'C:\CarInterior',
  [string]$ServiceName = 'CarInteriorApi',
  [string]$PostgresService = 'postgresql-x64-17'
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\common.ps1"
Assert-Admin

$pkg = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path (Join-Path $pkg 'app\CarInterior.Api.exe'))) { throw "Run this from the package folder (it must contain app\CarInterior.Api.exe)." }
$account = "NT SERVICE\$ServiceName"

foreach ($d in 'app', 'data', 'logs', 'keys', 'backups', 'config', 'deploy', 'releases') { New-Item -ItemType Directory -Force -Path (Join-Path $Root $d) | Out-Null }
# Lock the whole tree first. On Windows 11 (and many server images) C:\ lets every signed-in user MODIFY new
# sub-folders, which would let any local user replace the service's program files or read old copies. Only
# Administrators and SYSTEM own C:\CarInterior; the service gets exactly the extra rights granted below.
& icacls $Root /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not set permissions on $Root" }

& robocopy (Join-Path $pkg 'app') (Join-Path $Root 'app') /MIR /XF appsettings.Production.json /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy app failed ($LASTEXITCODE)" }
Copy-Item (Join-Path $pkg 'data\*') (Join-Path $Root 'data') -Force
Copy-Item (Join-Path $PSScriptRoot '*') (Join-Path $Root 'deploy') -Recurse -Force

$config = Join-Path $Root 'app\appsettings.Production.json'
if (-not (Test-Path $config)) {
  Copy-Item (Join-Path $PSScriptRoot 'appsettings.Production.example.json') $config
  Write-Host "Created $config from the template. Fill in WhatsApp/SMTP/owner details later (see the runbook)."
}

if (-not (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)) {
  New-Service -Name $ServiceName -DisplayName 'CarInterior.pk API' -Description 'CarInterior.pk orders API, panel and notification worker' `
    -BinaryPathName ('"' + (Join-Path $Root 'app\CarInterior.Api.exe') + '"') -StartupType Automatic | Out-Null
}
& sc.exe config $ServiceName obj= $account start= delayed-auto | Out-Null
if (Get-Service -Name $PostgresService -ErrorAction SilentlyContinue) { & sc.exe config $ServiceName depend= $PostgresService | Out-Null }
else { Write-Warning "PostgreSQL service '$PostgresService' not found; the API will retry the DB on its own, but check the service name." }
# Restart after 10 s, 30 s, 60 s; reset the failure count after a day.
& sc.exe failure $ServiceName reset= 86400 actions= restart/10000/restart/30000/restart/60000 | Out-Null
& sc.exe failureflag $ServiceName 1 | Out-Null

# Least privilege: read/execute the app and data; write only logs and keys; config readable only by admins, SYSTEM and the service.
& icacls (Join-Path $Root 'app') /grant "${account}:(OI)(CI)RX" | Out-Null
& icacls (Join-Path $Root 'data') /grant "${account}:(OI)(CI)RX" | Out-Null
& icacls (Join-Path $Root 'logs') /grant "${account}:(OI)(CI)M" | Out-Null
& icacls (Join-Path $Root 'keys') /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" "${account}:(OI)(CI)M" | Out-Null
& icacls (Join-Path $Root 'backups') /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" | Out-Null
& icacls (Join-Path $Root 'config') /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" | Out-Null
Protect-SecretFile -Path $config -ServiceAccount $account

Write-Host ""
Write-Host "Service '$ServiceName' installed (runs as $account, delayed auto-start, restarts on failure)."
$cfgText = Get-Content -Raw $config
if ($cfgText -match 'SET_BY_SETUP_DATABASE_SCRIPT') {
  Write-Host "NEXT: .\deploy\setup-database.ps1   (creates the database + app user and fills the connection string)"
} else {
  Write-Host "NEXT: Start-Service $ServiceName"
}
