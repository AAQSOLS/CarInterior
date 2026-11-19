# BE-P1+ verifier: requires PostgreSQL via CARINTERIOR_TEST_PG (no silent DB test skips).
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not $env:CARINTERIOR_TEST_PG) {
  $env:CARINTERIOR_TEST_PG = [Environment]::GetEnvironmentVariable("CARINTERIOR_TEST_PG", "User")
}
if (-not $env:CARINTERIOR_TEST_PG) {
  Write-Error "Set CARINTERIOR_TEST_PG to your PostgreSQL test connection string (see BUGS.md)."
}
$env:CARINTERIOR_REQUIRE_DB = "1"
# BE-011: the fixture wipes the test DB only with this flag (plus a *_test name on localhost).
$env:CARINTERIOR_ALLOW_DB_RESET = "1"
Push-Location $root
try {
  $prevEap = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  dotnet test --verbosity minimal
  $testExit = $LASTEXITCODE
  $ErrorActionPreference = $prevEap
  if ($testExit -ne 0) { exit $testExit }

  $ErrorActionPreference = "Continue"
  & (Join-Path $PSScriptRoot "import-catalog.ps1")
  $importExit = $LASTEXITCODE
  $ErrorActionPreference = $prevEap
  if ($importExit -ne 0) { exit $importExit }

  Write-Host "verify-backend: all checks passed."
} finally {
  Pop-Location
}