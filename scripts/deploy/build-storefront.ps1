# Builds the PUBLIC storefront folder for Cloudflare Pages (or cPanel): only site files, never src/, tests/, docs or scripts.
#   .\scripts\deploy\build-storefront.ps1 -ApiBaseUrl https://api.carinterior.pk/api/v1 -TurnstileSiteKey 0x4AAAA...
# Upload out\storefront with Cloudflare Pages "Direct upload" (or point a Pages project at it). The repo's own js/config.js stays empty.
param(
  [string]$ApiBaseUrl = 'https://api.carinterior.pk/api/v1',
  [string]$TurnstileSiteKey = '',
  [string]$Out
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $Out) { $Out = Join-Path $repo 'out\storefront' }
if ($ApiBaseUrl -notmatch '^https://[a-z0-9.-]+/api/v1$') { throw "ApiBaseUrl must look like https://api.carinterior.pk/api/v1" }
if ($TurnstileSiteKey -and $TurnstileSiteKey -notmatch '^[0-9A-Za-z_-]{10,100}$') { throw "TurnstileSiteKey looks wrong (use the SITE key, never the secret)." }

if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
New-Item -ItemType Directory -Force -Path $Out | Out-Null

$dirs = 'assets', 'css', 'js', 'data', 'images', 'images-opt', 'p', 'categories', 'fitment', 'partners', 'policies'
$files = 'index.html', 'sitemap.xml', 'robots.txt', '.htaccess', '_headers', 'favicon.ico', 'site.webmanifest'
foreach ($d in $dirs) { if (Test-Path (Join-Path $repo $d)) { Copy-Item (Join-Path $repo $d) (Join-Path $Out $d) -Recurse } }
foreach ($f in $files) { if (Test-Path (Join-Path $repo $f)) { Copy-Item (Join-Path $repo $f) (Join-Path $Out $f) } }

# Only public catalog data ships (private seller contacts live in the database, not in these files).
Get-ChildItem (Join-Path $Out 'data') -File | Where-Object { $_.Name -notin @('products.json', 'sellers.json') } | Remove-Item -Force

$cfgPath = Join-Path $Out 'js\config.js'
$cfg = Get-Content -Raw -Path $cfgPath
$cfg = $cfg -replace 'apiBaseUrl:\s*"[^"]*"', ('apiBaseUrl: "' + $ApiBaseUrl + '"')
$cfg = $cfg -replace 'turnstileSiteKey:\s*"[^"]*"', ('turnstileSiteKey: "' + $TurnstileSiteKey + '"')
Set-Content -Path $cfgPath -Value $cfg -Encoding UTF8
if ((Get-Content -Raw $cfgPath) -notmatch [regex]::Escape($ApiBaseUrl)) { throw "Failed to set apiBaseUrl in $cfgPath" }

$leaks = Get-ChildItem $Out -Recurse -File | Where-Object { $_.Extension -in '.cs', '.csproj', '.ps1', '.gs', '.md', '.slnx' -or $_.Name -like 'appsettings*' }
if ($leaks) { throw "Non-site files in the storefront output: $($leaks.FullName -join ', ')" }
if (-not $TurnstileSiteKey) { Write-Warning "No Turnstile site key: bot protection on checkout is off until you set one (and the API's Turnstile:SecretKey)." }
$count = (Get-ChildItem $Out -Recurse -File).Count
Write-Host "Storefront ready: $Out ($count files, apiBaseUrl=$ApiBaseUrl)"
