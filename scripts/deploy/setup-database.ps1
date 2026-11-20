# ONE-TIME database setup on the server (elevated PowerShell), after install-service.ps1:
#   .\deploy\setup-database.ps1
# Asks for the PostgreSQL superuser ("postgres") password once (never stored), then creates:
#   - role carinterior_app (LOGIN, no superuser/createdb/createrole) owning database "carinterior" -> used by the API and backups
#   - role carinterior_restore (LOGIN, CREATEDB only)                                               -> used by the weekly restore test
# Random passwords go only into ACL-protected files: C:\CarInterior\app\appsettings.Production.json and C:\CarInterior\config\restore.json.
# Then applies the EF migrations, imports the catalog and starts the service.
param(
  [string]$Root = 'C:\CarInterior',
  [string]$ServiceName = 'CarInteriorApi',
  [string]$PgBin,
  [string]$PgHost = '127.0.0.1',
  [int]$PgPort = 5432,
  [string]$SuperUser = 'postgres',
  [string]$Database = 'carinterior',
  [switch]$RotatePasswords
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\common.ps1"
Assert-Admin
$bin = Get-PgBin $PgBin
$psql = Join-Path $bin 'psql.exe'
$config = Join-Path $Root 'app\appsettings.Production.json'
if (-not (Test-Path $config)) { throw "Run install-service.ps1 first ($config missing)." }

$secure = Read-Host -AsSecureString "PostgreSQL '$SuperUser' password"
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try { $superPw = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
$super = [pscustomobject]@{ Host = $PgHost; Port = "$PgPort"; Database = 'postgres'; Username = $SuperUser; Password = $superPw }

function Invoke-Sql([string]$db, [string]$sql) {
  $r = Invoke-PgTool -Exe $psql -Arguments @('-h', $PgHost, '-p', "$PgPort", '-U', $SuperUser, '-d', $db, '-v', 'ON_ERROR_STOP=1', '-q', '-t', '-A') -Connection $super -StdIn $sql
  if ($r.ExitCode -ne 0) { throw "psql failed: $($r.Output)" }
  return $r.Output.Trim()
}

# Safety: PostgreSQL must not listen on the network (spec section 2).
$listen = Invoke-Sql 'postgres' 'SHOW listen_addresses;'
if ($listen -notin @('localhost', '127.0.0.1', '127.0.0.1,::1', 'localhost,127.0.0.1', '::1,127.0.0.1')) {
  Write-Warning "listen_addresses = '$listen'. Set it to 'localhost' in postgresql.conf and restart PostgreSQL. The server must not expose port $PgPort."
}

$cfg = Get-Content -Raw $config | ConvertFrom-Json
$hasApp = (Invoke-Sql 'postgres' "SELECT count(*) FROM pg_roles WHERE rolname = 'carinterior_app';") -eq '1'
$appPw = $null
if (-not $hasApp -or $RotatePasswords -or $cfg.ConnectionStrings.Default -match 'SET_BY_SETUP_DATABASE_SCRIPT') { $appPw = New-RandomSecret 32 }
$restorePw = New-RandomSecret 32

# Passwords travel on stdin, never as command-line arguments. Only [A-Za-z0-9] characters, so no quoting issues.
$sql = @"
DO `$`$ BEGIN
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'carinterior_app') THEN
    CREATE ROLE carinterior_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;
  END IF;
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'carinterior_restore') THEN
    CREATE ROLE carinterior_restore LOGIN NOSUPERUSER CREATEDB NOCREATEROLE NOREPLICATION;
  END IF;
END `$`$;
ALTER ROLE carinterior_restore PASSWORD '$restorePw';
"@
if ($appPw) { $sql += "`nALTER ROLE carinterior_app PASSWORD '$appPw';" }
Invoke-Sql 'postgres' $sql | Out-Null

if ((Invoke-Sql 'postgres' "SELECT count(*) FROM pg_database WHERE datname = '$Database';") -ne '1') {
  Invoke-Sql 'postgres' "CREATE DATABASE $Database OWNER carinterior_app ENCODING 'UTF8' TEMPLATE template0;" | Out-Null
}
# Nobody else may connect or create objects (PostgreSQL 15+ already limits public schema; be explicit).
Invoke-Sql $Database @"
REVOKE ALL ON DATABASE $Database FROM PUBLIC;
GRANT CONNECT, TEMPORARY ON DATABASE $Database TO carinterior_app;
ALTER SCHEMA public OWNER TO carinterior_app;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
"@ | Out-Null

if ($appPw) {
  $cfg.ConnectionStrings.Default = "Host=$PgHost;Port=$PgPort;Database=$Database;Username=carinterior_app;Password=$appPw"
  $cfg | ConvertTo-Json -Depth 10 | Set-Content -Path $config -Encoding UTF8
  Protect-SecretFile -Path $config -ServiceAccount "NT SERVICE\$ServiceName"
  Write-Host "Connection string written to $config (ACL-protected)."
}
$restoreFile = Join-Path $Root 'config\restore.json'
@{ ConnectionString = "Host=$PgHost;Port=$PgPort;Database=postgres;Username=carinterior_restore;Password=$restorePw" } |
  ConvertTo-Json | Set-Content -Path $restoreFile -Encoding UTF8
Protect-SecretFile -Path $restoreFile
$superPw = $null

$exe = Join-Path $Root 'app\CarInterior.Api.exe'
$prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
Push-Location (Join-Path $Root 'app')
try {
  & $exe migrate; if ($LASTEXITCODE -ne 0) { throw "migrate failed" }
  & $exe import-catalog; if ($LASTEXITCODE -ne 0) { throw "import-catalog failed (catalog differs from data\products.json)" }
} finally { Pop-Location; $ErrorActionPreference = $prev }

# A RUNNING service still holds the old DB password in memory: after a rotation it must restart to pick up the new one.
if ((Get-Service $ServiceName).Status -eq 'Running') { Restart-Service $ServiceName } else { Start-Service $ServiceName }
if (Wait-Healthy) { Write-Host "API is up: http://127.0.0.1:5077/api/v1/health" }
else { throw "API did not become healthy within 60 s. Check $Root\logs and the Windows Event Log." }
Write-Host "NEXT: .\deploy\register-tasks.ps1 (backups) and, for the first owner login: & '$exe' create-owner you@example.com"
