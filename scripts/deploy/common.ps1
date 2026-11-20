# Shared helpers for the deploy scripts (Windows PowerShell 5.1 compatible). Dot-source: . "$PSScriptRoot\common.ps1"

function Assert-Admin {
  $id = [Security.Principal.WindowsIdentity]::GetCurrent()
  $p = New-Object Security.Principal.WindowsPrincipal($id)
  if (-not $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script from an elevated PowerShell (Run as administrator)."
  }
}

function Get-PgBin {
  param([string]$PgBin)
  if ($PgBin -and (Test-Path (Join-Path $PgBin "pg_dump.exe"))) { return $PgBin }
  $found = Get-ChildItem "C:\Program Files\PostgreSQL\*\bin\pg_dump.exe" -ErrorAction SilentlyContinue |
    Sort-Object { [int]($_.Directory.Parent.Name -replace '\D', '') } -Descending | Select-Object -First 1
  if (-not $found) { throw "PostgreSQL bin folder not found. Pass -PgBin 'C:\Program Files\PostgreSQL\17\bin'." }
  return $found.DirectoryName
}

# Parses an Npgsql connection string into host/port/database/username/password.
function ConvertFrom-ConnectionString {
  param([Parameter(Mandatory)][string]$ConnectionString)
  $map = @{}
  foreach ($part in $ConnectionString.Split(';')) {
    if ($part -match '^\s*([^=]+?)\s*=\s*(.*)$') { $map[$matches[1].Trim().ToLowerInvariant()] = $matches[2] }
  }
  $port = '5432'
  if ($map.ContainsKey('port')) { $port = $map['port'] }
  return [pscustomobject]@{
    Host     = $map['host']
    Port     = $port
    Database = $map['database']
    Username = $map['username']
    Password = $map['password']
  }
}

# Reads ConnectionStrings:Default from the API's appsettings.Production.json.
function Get-AppConnection {
  param([Parameter(Mandatory)][string]$ConfigPath)
  if (-not (Test-Path $ConfigPath)) { throw "Config not found: $ConfigPath" }
  $cfg = Get-Content -Raw -Path $ConfigPath | ConvertFrom-Json
  $cs = $cfg.ConnectionStrings.Default
  if (-not $cs -or $cs -match 'SET_BY_SETUP_DATABASE_SCRIPT|CHANGE_ME') { throw "ConnectionStrings:Default is not set in $ConfigPath (run setup-database.ps1)." }
  return ConvertFrom-ConnectionString $cs
}

# Runs a PostgreSQL tool with the password only in this process's environment (never on the command line).
function Invoke-PgTool {
  param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string[]]$Arguments,
    [Parameter(Mandatory)]$Connection,
    [string]$StdIn
  )
  $old = $env:PGPASSWORD
  $env:PGPASSWORD = $Connection.Password
  $prevEap = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try {
    if ($StdIn) { $out = $StdIn | & $Exe @Arguments 2>&1 } else { $out = & $Exe @Arguments 2>&1 }
    $code = $LASTEXITCODE
  } finally {
    $ErrorActionPreference = $prevEap
    $env:PGPASSWORD = $old
  }
  return [pscustomobject]@{ ExitCode = $code; Output = ($out | Out-String) }
}

function New-RandomSecret {
  param([int]$Length = 32)
  $chars = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'.ToCharArray()
  $bytes = New-Object byte[] $Length
  [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
  return -join ($bytes | ForEach-Object { $chars[$_ % $chars.Length] })
}

# Files readable only by Administrators, SYSTEM and (optionally) the service's virtual account.
function Protect-SecretFile {
  param([Parameter(Mandatory)][string]$Path, [string]$ServiceAccount)
  & icacls $Path /inheritance:r | Out-Null
  & icacls $Path /grant:r "*S-1-5-32-544:(F)" "*S-1-5-18:(F)" | Out-Null   # Administrators, SYSTEM
  if ($ServiceAccount) { & icacls $Path /grant:r "${ServiceAccount}:(R)" | Out-Null }
}

function Write-Log {
  param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Message)
  $line = "{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $Message
  Write-Host $line
  $dir = Split-Path -Parent $Path
  if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
  Add-Content -Path $Path -Value $line -Encoding UTF8
}

function Wait-Healthy {
  param([string]$Url = 'http://127.0.0.1:5077/api/v1/health', [int]$Seconds = 60)
  $deadline = (Get-Date).AddSeconds($Seconds)
  while ((Get-Date) -lt $deadline) {
    try {
      $r = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 5
      if ($r.StatusCode -eq 200 -and $r.Content -match '"ok"') { return $true }
    } catch { }
    Start-Sleep -Seconds 2
  }
  return $false
}
