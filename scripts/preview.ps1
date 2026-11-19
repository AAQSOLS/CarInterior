# Local preview — CarInterior.pk storefront
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$port = 8777
Write-Host "CarInterior.pk preview at http://localhost:$port/" -ForegroundColor Cyan
Write-Host "Press Ctrl+C to stop."
python -m http.server $port