# Weekly restore test (spec section 2): restores the newest backup into a scratch database, checks it, then drops it.
# Runs as SYSTEM via register-tasks.ps1. Uses the CREATEDB-only role from C:\CarInterior\config\restore.json.
param(
  [string]$Root = 'C:\CarInterior',
  [string]$BackupDir,
  [string]$RestoreConfig,
  [string]$PgBin,
  [string]$ScratchDb = 'carinterior_restore_test'
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\common.ps1"
if (-not $BackupDir) { $BackupDir = Join-Path $Root 'backups' }
if (-not $RestoreConfig) { $RestoreConfig = Join-Path $Root 'config\restore.json' }
$log = Join-Path $Root 'logs\backup.log'
if ($ScratchDb -notmatch '^[a-z0-9_]+_restore_test$') { throw "Scratch database name must end with _restore_test" }

$conn = $null
try {
  $bin = Get-PgBin $PgBin
  $conn = ConvertFrom-ConnectionString ((Get-Content -Raw $RestoreConfig | ConvertFrom-Json).ConnectionString)
  $latest = Get-ChildItem $BackupDir -Filter '*.dump' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if (-not $latest) { throw "No backups in $BackupDir" }
  if ($latest.LastWriteTime -lt (Get-Date).AddHours(-36)) { throw "Newest backup is older than 36 h: $($latest.Name)" }

  $common = @('-h', $conn.Host, '-p', $conn.Port, '-U', $conn.Username, '--no-password')
  Invoke-PgTool -Exe (Join-Path $bin 'dropdb.exe') -Connection $conn -Arguments ($common + @('--if-exists', $ScratchDb)) | Out-Null
  $r = Invoke-PgTool -Exe (Join-Path $bin 'createdb.exe') -Connection $conn -Arguments ($common + @($ScratchDb))
  if ($r.ExitCode -ne 0) { throw "createdb failed: $($r.Output)" }

  $r = Invoke-PgTool -Exe (Join-Path $bin 'pg_restore.exe') -Connection $conn -Arguments ($common + @('-d', $ScratchDb, '--no-owner', '--no-acl', '--exit-on-error', $latest.FullName))
  if ($r.ExitCode -ne 0) { throw "pg_restore failed: $($r.Output)" }

  # SQL goes on stdin: Windows PowerShell 5.1 mangles embedded double quotes in native arguments.
  $check = 'SELECT (SELECT count(*) FROM products WHERE active) || '','' || (SELECT count(*) FROM sellers) || '','' || (SELECT count(*) FROM orders) || '','' || (SELECT count(*) FROM "__EFMigrationsHistory");'
  $r = Invoke-PgTool -Exe (Join-Path $bin 'psql.exe') -Connection $conn -Arguments ($common + @('-d', $ScratchDb, '-t', '-A', '-q', '-v', 'ON_ERROR_STOP=1')) -StdIn $check
  if ($r.ExitCode -ne 0) { throw "Check query failed: $($r.Output)" }
  $parts = $r.Output.Trim().Split(',')
  if ([int]$parts[0] -lt 1 -or [int]$parts[1] -lt 1 -or [int]$parts[3] -lt 1) { throw "Restored data looks empty: products=$($parts[0]) sellers=$($parts[1]) migrations=$($parts[3])" }
  Write-Log $log "RESTORE TEST OK: $($latest.Name) -> products=$($parts[0]) sellers=$($parts[1]) orders=$($parts[2]) migrations=$($parts[3])"
  $code = 0
} catch {
  Write-Log $log "RESTORE TEST FAILED: $($_.Exception.Message)"
  $code = 1
} finally {
  if ($conn) { Invoke-PgTool -Exe (Join-Path (Get-PgBin $PgBin) 'dropdb.exe') -Connection $conn -Arguments @('-h', $conn.Host, '-p', $conn.Port, '-U', $conn.Username, '--no-password', '--if-exists', $ScratchDb) | Out-Null }
}
exit $code
