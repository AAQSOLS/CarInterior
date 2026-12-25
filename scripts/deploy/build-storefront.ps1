# Builds the PUBLIC storefront folder for Cloudflare Pages: only site files, never src/, tests/, docs, data/ or scripts.
#   .\scripts\deploy\build-storefront.ps1 -ApiBaseUrl https://api.carinterior.pk/api/v1 -TurnstileSiteKey 0x4AAAA...
#   .\scripts\deploy\build-storefront.ps1 -NoApi      # no backend yet: checkout offers "Order on WhatsApp" instead
# Run python scripts\build-seo-pages.py first. Upload out\storefront with Cloudflare Pages "Direct upload"
# (or point a Pages project at it). The repo's own js/config.js stays empty.
param(
  [string]$ApiBaseUrl = 'https://api.carinterior.pk/api/v1',
  [string]$TurnstileSiteKey = '',
  [string]$Out,
  # No backend yet (hosting roadmap Phase 2): writes apiBaseUrl "" into the built js/config.js.
  [switch]$NoApi
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $Out) { $Out = Join-Path $repo 'out\storefront' }
# One absolute path for every step below: Remove-Item and Copy-Item resolve a relative -Out against PowerShell's
# location, but [System.IO.File] resolves it against the process folder, which Set-Location does not change.
$Out = [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)).TrimEnd('\', '/')
# The output folder is deleted first, so refuse any folder whose deletion would lose work: the repo or a folder above
# it, a folder holding a .git, or a folder inside the repo other than one under out\ (git-ignored build output).
$ic = [System.StringComparison]::OrdinalIgnoreCase
$outKey = $Out + '\'
$repoKey = [System.IO.Path]::GetFullPath($repo).TrimEnd('\', '/') + '\'
if ($repoKey.StartsWith($outKey, $ic)) { throw "-Out must not be the repo or a folder above it: $Out" }
if ($outKey.StartsWith($repoKey, $ic) -and -not ($outKey.StartsWith($repoKey + 'out\', $ic) -and $outKey.Length -gt ($repoKey + 'out\').Length)) {
  throw "-Out inside the repo must be a folder under out\ (it is deleted and rebuilt): $Out"
}
if (Test-Path -LiteralPath (Join-Path $Out '.git')) { throw "-Out holds a .git folder, so it is not a build folder: $Out" }
if ($NoApi) {
  if ($PSBoundParameters.ContainsKey('ApiBaseUrl')) { throw "Use either -NoApi or -ApiBaseUrl, not both." }
  $ApiBaseUrl = ''
} elseif ($ApiBaseUrl -notmatch '^https://[a-z0-9.-]+/api/v1$') {
  throw "ApiBaseUrl must look like https://api.carinterior.pk/api/v1 (or use -NoApi when there is no backend yet)"
}
if ($TurnstileSiteKey -and $TurnstileSiteKey -notmatch '^[0-9A-Za-z_-]{10,100}$') { throw "TurnstileSiteKey looks wrong (use the SITE key, never the secret)." }

# Exactly the public site. Never data/ (no page reads it at runtime, and sellers.json holds shop details),
# fitment/ or partners/ (old URLs, replaced by cars/ and shops/), or .htaccess (the site is not on an Apache host).
$dirs = 'assets', 'css', 'js', 'images', 'images-opt', 'p', 'categories', 'cars', 'shops', 'policies', 'about', 'guides', '.well-known'
$files = 'index.html', '404.html', 'sitemap.xml', 'sitemap-images.xml', 'google-merchant-feed.xml', 'robots.txt', 'llms.txt', '_headers', 'favicon.ico', 'site.webmanifest'
$optional = 'favicon.ico', 'site.webmanifest'
$missing = @(($dirs + $files) | Where-Object { $_ -notin $optional -and -not (Test-Path (Join-Path $repo $_)) })
# Without these the site is broken, so stop here: no 404.html = Pages answers unknown URLs with the home page; no
# cars/ or shops/ = every page's menu links to a 404; no _headers = no noindex on *.pages.dev; no sitemap or robots.txt.
$fatal = @($missing | Where-Object { $_ -in 'index.html', '404.html', 'js', 'css', 'p', 'categories', 'cars', 'shops', 'policies', 'sitemap.xml', 'sitemap-images.xml', 'robots.txt', '_headers' })
if ($fatal) { throw "Missing from the repo: $($fatal -join ', '). Run python scripts\build-seo-pages.py first." }

if (Test-Path -LiteralPath $Out) { Remove-Item -LiteralPath $Out -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Out | Out-Null

foreach ($d in $dirs) { if (Test-Path (Join-Path $repo $d)) { Copy-Item (Join-Path $repo $d) (Join-Path $Out $d) -Recurse } }
foreach ($f in $files) { if (Test-Path (Join-Path $repo $f)) { Copy-Item (Join-Path $repo $f) (Join-Path $Out $f) } }
if ($missing) { Write-Warning "Not in the repo, so not deployed: $($missing -join ', ')." }

# Read and write config.js as UTF-8 without a BOM. Windows PowerShell's Get-Content reads a file without a BOM as ANSI,
# which turned the dashes in primarySellerHours into garbage characters.
$cfgPath = Join-Path $Out 'js\config.js'
$utf8 = New-Object System.Text.UTF8Encoding($false)
$cfg = [System.IO.File]::ReadAllText($cfgPath, $utf8)
$cfg = $cfg -replace 'apiBaseUrl:\s*"[^"]*"', ('apiBaseUrl: "' + $ApiBaseUrl + '"')
$cfg = $cfg -replace 'turnstileSiteKey:\s*"[^"]*"', ('turnstileSiteKey: "' + $TurnstileSiteKey + '"')
[System.IO.File]::WriteAllText($cfgPath, $cfg, $utf8)
$cfg = [System.IO.File]::ReadAllText($cfgPath, $utf8)
if ($cfg -notmatch ('apiBaseUrl:\s*"' + [regex]::Escape($ApiBaseUrl) + '"')) { throw "Failed to set apiBaseUrl in $cfgPath" }
# With no backend, customers order on WhatsApp, so the business number must be set.
if ($NoApi -and $cfg -notmatch 'whatsappE164:\s*"92\d{10}"') { throw "-NoApi needs whatsappE164 (92XXXXXXXXXX) in js/config.js for WhatsApp orders." }

$leaks = Get-ChildItem $Out -Recurse -File | Where-Object { $_.Extension -in '.cs', '.csproj', '.ps1', '.gs', '.md', '.slnx' -or $_.Name -like 'appsettings*' }
if ($leaks) { throw "Non-site files in the storefront output: $($leaks.FullName -join ', ')" }

# data/ is not deployed, so no page or script may read it at runtime.
$pages = Get-ChildItem $Out -Recurse -File -Include *.html, *.js, *.xml
$dataReads = @($pages | Select-String -Pattern '(?<![\w.-])/data/|["'']data/' -List)
if ($dataReads) { throw "These files read /data/, which is not deployed: $(($dataReads | ForEach-Object { $_.Path }) -join ', ')" }
# Old URLs are gone (fitment/ and partners/ folders, the -pakistan category slugs): nothing may link to them.
$oldLinks = @($pages | Select-String -Pattern '/(fitment|partners)/|/categories/[a-z0-9-]+-pakistan/' -List)
if ($oldLinks) { throw "Old URLs still linked in $($oldLinks.Count) file(s), e.g. $($oldLinks[0].Path). Re-run python scripts\build-seo-pages.py (it deletes stale generated folders)." }

if (-not $NoApi -and -not $TurnstileSiteKey) { Write-Warning "No Turnstile site key: bot protection on checkout is off until you set one (and the API's Turnstile:SecretKey)." }
$count = (Get-ChildItem $Out -Recurse -File).Count
$mode = if ($NoApi) { 'apiBaseUrl="" (no backend: WhatsApp orders)' } else { "apiBaseUrl=$ApiBaseUrl" }
Write-Host "Storefront ready: $Out ($count files, $mode)"
