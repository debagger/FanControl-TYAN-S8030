#requires -RunAsAdministrator
<#
  Verifies the packaged folder (publish\app): both executables sit side by side,
  the service starts from that folder, serves the API and the UI, and the tray
  process can see the service binary next to itself (which is what enables the
  "install service" menu item).

  Leaves the packaged service running.
#>
$ErrorActionPreference = 'Continue'

$root = Split-Path $PSScriptRoot -Parent
$app = Join-Path $root 'publish\app'
$log = Join-Path $PSScriptRoot 'verify-package.log'
"=== verify-package $(Get-Date -Format o) ===" | Set-Content -Path $log -Encoding UTF8
function Log([string]$m) { $m | Tee-Object -FilePath $log -Append | Out-Host }

Log "--- stop every FanControl process ---"
Get-Process -Name 'FanControl.*' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

$serviceExe = Join-Path $app 'FanControl.Service.exe'
$trayExe = Join-Path $app 'FanControl.Tray.exe'

Log ("service beside tray: " + (Test-Path $serviceExe) + "  (tray base dir = " + $app + ")")
Log ("tray exe: " + (Test-Path $trayExe))

$files = Get-ChildItem $app -Recurse -File
Log ("package: {0} files, {1} MB" -f $files.Count, [math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 1))

Log "--- start packaged service ---"
Start-Process -FilePath $serviceExe -WorkingDirectory $app | Out-Null
Start-Sleep -Seconds 9

try {
    $info = Invoke-RestMethod 'http://127.0.0.1:5080/api/info' -TimeoutSec 10
    Log ("  /api/info    firmware=" + $info.firmware + "  ipmiAvailable=" + $info.ipmiAvailable)
    $sensors = Invoke-RestMethod 'http://127.0.0.1:5080/api/sensors' -TimeoutSec 15
    Log ("  /api/sensors count=" + $sensors.Count)
    $page = Invoke-WebRequest 'http://127.0.0.1:5080/' -UseBasicParsing -TimeoutSec 10
    Log ("  /            status=" + $page.StatusCode + " length=" + $page.Content.Length)
}
catch { Log ("  FAILED: " + $_.Exception.Message) }

Log "--- processes ---"
Get-Process -Name 'FanControl.*' -ErrorAction SilentlyContinue |
    Select-Object Name, Id | Format-Table -AutoSize | Out-String | ForEach-Object { Log $_ }

Log "=== done ==="
