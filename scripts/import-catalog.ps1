# Upserts data/sellers.json and data/products.json into PostgreSQL (BE-P1).
# Uses CARINTERIOR_TEST_PG when set, else ConnectionStrings__Default / appsettings.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not $env:CARINTERIOR_TEST_PG) {
  $env:CARINTERIOR_TEST_PG = [Environment]::GetEnvironmentVariable("CARINTERIOR_TEST_PG", "User")
}
if ($env:CARINTERIOR_TEST_PG) {
  $env:ConnectionStrings__Default = $env:CARINTERIOR_TEST_PG
}
$env:ASPNETCORE_ENVIRONMENT = "Development"
Push-Location (Join-Path $root "src\CarInterior.Api")
try {
  dotnet run --no-launch-profile -- import-catalog @args
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} finally {
  Pop-Location
}