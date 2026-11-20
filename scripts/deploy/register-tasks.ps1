# Registers the scheduled jobs (elevated PowerShell, once after setup-database.ps1):
#   - "CarInterior nightly backup"  every day 02:30 (as SYSTEM)
#   - "CarInterior restore test"    every Sunday 04:00 (as SYSTEM)
param([string]$Root = 'C:\CarInterior')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\common.ps1"
Assert-Admin

$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 2) -RestartCount 2 -RestartInterval (New-TimeSpan -Minutes 15)

$jobs = @(
  @{ Name = 'CarInterior nightly backup'; Script = 'backup.ps1'; Trigger = (New-ScheduledTaskTrigger -Daily -At '02:30') },
  @{ Name = 'CarInterior restore test'; Script = 'restore-test.ps1'; Trigger = (New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday -At '04:00') }
)
foreach ($j in $jobs) {
  $script = Join-Path $Root "deploy\$($j.Script)"
  $action = New-ScheduledTaskAction -Execute $ps -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$script`" -Root `"$Root`""
  Register-ScheduledTask -TaskName $j.Name -Action $action -Trigger $j.Trigger -Principal $principal -Settings $settings -Force | Out-Null
  Write-Host "Registered: $($j.Name)"
}
Write-Host "Run once now to check: Start-ScheduledTask 'CarInterior nightly backup'; then read $Root\logs\backup.log"
