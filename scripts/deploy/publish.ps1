# Builds a deployable package: out\carinterior-<stamp>\{app, data, deploy}. Run on any dev machine with the .NET 10 SDK.
#   .\scripts\deploy\publish.ps1
# Copy the package folder to the server, then run deploy\install-service.ps1 (first time) or deploy\update-service.ps1.
param(
  [string]$OutRoot
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $OutRoot) { $OutRoot = Join-Path $repo 'out' }
$stamp = Get-Date -Format 'yyyyMMdd-HHmm'
$pkg = Join-Path $OutRoot "carinterior-$stamp"
$app = Join-Path $pkg 'app'

$panelIndex = Join-Path $repo 'src\CarInterior.Api\wwwroot\panel\index.html'
if ((Get-Content -Raw $panelIndex) -notmatch '/panel/assets/') {
  Write-Warning "The React panel is NOT built (wwwroot\panel has the placeholder). Run 'npm install; npm run build' in panel\ first, or the panel shows a 'not built' page."
}

$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
& dotnet publish (Join-Path $repo 'src\CarInterior.Api\CarInterior.Api.csproj') -c Release -r win-x64 --self-contained false -o $app --nologo -v q
$code = $LASTEXITCODE
$ErrorActionPreference = $prevEap
if ($code -ne 0) { throw "dotnet publish failed ($code)" }

# Never ship development settings or a real production config.
Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $app 'appsettings.Development.json'), (Join-Path $app 'appsettings.Production.json')

New-Item -ItemType Directory -Force -Path (Join-Path $pkg 'data'), (Join-Path $pkg 'deploy') | Out-Null
Copy-Item (Join-Path $repo 'data\products.json'), (Join-Path $repo 'data\sellers.json') (Join-Path $pkg 'data')
Copy-Item (Join-Path $PSScriptRoot '*') (Join-Path $pkg 'deploy') -Recurse

$hash = (Get-FileHash (Join-Path $app 'CarInterior.Api.dll') -Algorithm SHA256).Hash
Set-Content -Path (Join-Path $pkg 'VERSION.txt') -Value "carinterior $stamp`r`ngit $(& git -C $repo rev-parse --short HEAD 2>$null)`r`nCarInterior.Api.dll sha256 $hash" -Encoding ASCII
Write-Host "Package ready: $pkg"
