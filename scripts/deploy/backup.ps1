# Nightly database backup (scheduled by register-tasks.ps1, runs as SYSTEM). Spec section 2: nightly, 30-day retention, off-site, encrypted.
#   .\deploy\backup.ps1                        # uses C:\CarInterior\app\appsettings.Production.json
#   .\deploy\backup.ps1 -RcloneRemote b2crypt:carinterior-backups
# Off-site + encryption: set up an rclone "crypt" remote over Backblaze B2 / OneDrive / S3 (runbook section 8), then put its name in
# C:\CarInterior\config\backup.json  {"RcloneRemote": "b2crypt:carinterior-backups"}  or pass -RcloneRemote.
param(
  [string]$Root = 'C:\CarInterior',
  [string]$ConfigPath,
  [string]$BackupDir,
  [string]$RcloneRemote,
  [string]$RcloneExe = 'rclone.exe',
  [int]$RetentionDays = 30,
  [string]$PgBin,
  [string]$Tag = 'nightly'
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\common.ps1"
if (-not $ConfigPath) { $ConfigPath = Join-Path $Root 'app\appsettings.Production.json' }
if (-not $BackupDir) { $BackupDir = Join-Path $Root 'backups' }
$log = Join-Path $Root 'logs\backup.log'
try {
  $bin = Get-PgBin $PgBin
  $conn = Get-AppConnection $ConfigPath
  $bcfg = Join-Path $Root 'config\backup.json'
  if (Test-Path $bcfg) {
    $b = Get-Content -Raw $bcfg | ConvertFrom-Json
    if (-not $RcloneRemote -and $b.RcloneRemote) { $RcloneRemote = $b.RcloneRemote }
    if ($b.RcloneExe) { $RcloneExe = $b.RcloneExe }
    if ($b.RcloneConfig) { $env:RCLONE_CONFIG = $b.RcloneConfig }
  }
  New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null
  $file = Join-Path $BackupDir ("{0}-{1:yyyyMMdd-HHmmss}-{2}.dump" -f $conn.Database, (Get-Date), $Tag)

  $r = Invoke-PgTool -Exe (Join-Path $bin 'pg_dump.exe') -Connection $conn -Arguments @(
    '-h', $conn.Host, '-p', $conn.Port, '-U', $conn.Username, '-d', $conn.Database,
    '--format=custom', '--compress=6', '--no-password', '--file', $file)
  if ($r.ExitCode -ne 0) { throw "pg_dump failed: $($r.Output)" }

  # A backup that can't be listed is not a backup.
  $list = Invoke-PgTool -Exe (Join-Path $bin 'pg_restore.exe') -Connection $conn -Arguments @('--list', $file)
  if ($list.ExitCode -ne 0 -or $list.Output -notmatch 'TABLE DATA public orders') { throw "Backup verification failed for $file" }
  $size = [math]::Round((Get-Item $file).Length / 1KB)
  Write-Log $log "Backup OK: $file ($size KB)"

  if ($RcloneRemote) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $out = & $RcloneExe copy $file $RcloneRemote --log-level ERROR 2>&1 | Out-String
    $code = $LASTEXITCODE; $ErrorActionPreference = $prev
    if ($code -ne 0) { throw "Off-site copy to $RcloneRemote failed: $out" }
    Write-Log $log "Off-site copy OK: $RcloneRemote"
  } else {
    Write-Log $log "WARNING: no off-site copy (set RcloneRemote). A disk failure or ransomware would lose the backups."
  }

  Get-ChildItem $BackupDir -Filter '*.dump' | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-$RetentionDays) } |
    ForEach-Object { Remove-Item $_.FullName -Force; Write-Log $log "Deleted old backup $($_.Name)" }
  exit 0
} catch {
  Write-Log $log "BACKUP FAILED: $($_.Exception.Message)"
  exit 1
}
