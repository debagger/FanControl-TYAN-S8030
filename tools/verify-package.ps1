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

    # Endpoint smoke: every GET plus one POST with a deliberately invalid channel.
    # Channel 99 is rejected with 400 before any IPMI access, so no hardware is
    # touched. fans/all and probe are NOT included: they change fan duty.
    $status = Invoke-RestMethod 'http://127.0.0.1:5080/api/status' -TimeoutSec 10
    Log ("  /api/status  active=" + $status.active + "  periodSeconds=" + $status.periodSeconds)
    $profile = Invoke-RestMethod 'http://127.0.0.1:5080/api/profile' -TimeoutSec 10
    Log ("  /api/profile channels=" + $profile.channels.Count)
    $settings = Invoke-RestMethod 'http://127.0.0.1:5080/api/settings' -TimeoutSec 10
    Log ("  /api/settings fans=" + $settings.fans.Count)
    $history = Invoke-RestMethod 'http://127.0.0.1:5080/api/history' -TimeoutSec 15
    Log ("  /api/history sensors=" + $history.sensors.Count + "  series=" + $history.series.Count + "  intervalSeconds=" + $history.intervalSeconds)
    $selInfo = Invoke-RestMethod 'http://127.0.0.1:5080/api/sel/info' -TimeoutSec 15
    Log ("  /api/sel/info  entries=" + $selInfo.entryCount + "  cache=" + $selInfo.cacheState + " cached=" + $selInfo.cachedCount)
    $selEntries = Invoke-RestMethod 'http://127.0.0.1:5080/api/sel/entries?limit=5' -TimeoutSec 20
    Log ("  /api/sel/entries got=" + $selEntries.entries.Count + "  loading=" + $selEntries.loading + "  cached=" + $selEntries.cachedCount)
    try {
        Invoke-RestMethod 'http://127.0.0.1:5080/api/fans/99?duty=50' -Method Post -TimeoutSec 10 | Out-Null
        Log '  POST /api/fans/99: UNEXPECTED SUCCESS (regression!)'
    }
    catch {
        Log ('  POST /api/fans/99 rejected as expected (400): ' + $_.Exception.Message)
    }
}
catch { Log ("  FAILED: " + $_.Exception.Message) }

Log "--- processes ---"
Get-Process -Name 'FanControl.*' -ErrorAction SilentlyContinue |
    Select-Object Name, Id | Format-Table -AutoSize | Out-String | ForEach-Object { Log $_ }

Log "=== done ==="
