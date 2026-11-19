# CarInterior.pk — pre-flight checks before Nexus upload
$root = Resolve-Path (Join-Path $PSScriptRoot "..")

Write-Host "CarInterior go-live verifier" -ForegroundColor Cyan
Write-Host "Root: $root`n"

$fail = 0

function Require-Path($rel) {
  $p = Join-Path $root $rel
  if (-not (Test-Path $p)) {
    Write-Host "[FAIL] Missing: $rel" -ForegroundColor Red
    $script:fail++
  } else {
    Write-Host "[OK]   $rel"
  }
}

Require-Path "index.html"
Require-Path "js\config.js"
Require-Path "js\tracking.js"
Require-Path "sitemap.xml"
Require-Path "robots.txt"
Require-Path ".htaccess"
Require-Path "images-opt\thumb"
Require-Path "policies\shipping\index.html"
Require-Path "google-apps-script\CarInteriorBackend.gs"

$cfg = Get-Content (Join-Path $root "js\config.js") -Raw
if ($cfg.Contains("ordersWebhookUrl: """"")) {
  Write-Host "[WARN] ordersWebhookUrl is empty - deploy Apps Script first" -ForegroundColor Yellow
} elseif ($cfg.Contains("ordersWebhookUrl: ""https://script.google.com")) {
  Write-Host "[OK]   ordersWebhookUrl is set"
} else {
  Write-Host "[WARN] ordersWebhookUrl may be invalid" -ForegroundColor Yellow
}

if (Test-Path (Join-Path $root "google-apps-script\OrdersWebhook.gs")) {
  Write-Host "[FAIL] google-apps-script\OrdersWebhook.gs is back - it has a second doPost and must be deleted" -ForegroundColor Red
  $fail++
}

node (Join-Path $root "scripts\test-gas-backend.js") | Out-Null
if ($LASTEXITCODE -ne 0) {
  Write-Host "[FAIL] Apps Script offline tests failed - run: node scripts\test-gas-backend.js" -ForegroundColor Red
  $fail++
} else {
  Write-Host "[OK]   Apps Script offline tests pass"
}

if ($fail -gt 0) {
  Write-Host "`n$fail blocking issue(s). Fix before upload." -ForegroundColor Red
  exit 1
}
Write-Host "`nStatic site bundle looks complete. Complete GO-LIVE-RUNBOOK.md steps A1-C1 for live orders." -ForegroundColor Green
exit 0