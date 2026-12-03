#requires -RunAsAdministrator
<#
  End-to-end check of the regulation loop on live hardware.

  Configures CPU_FAN (channel 0) for automatic regulation with a 70 C threshold and
  a 25 % floor, then samples /api/status while the fan descends from the 100 % it
  starts at. Also prints the control log the loop writes.

  Leaves the service running.
#>
$ErrorActionPreference = 'Continue'

$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'src\FanControl.Service\bin\Release\net10.0-windows\FanControl.Service.exe'
$log = Join-Path $PSScriptRoot 'verify-regulation.log'
"=== verify-regulation $(Get-Date -Format o) ===" | Set-Content -Path $log -Encoding UTF8
function Log([string]$m) { $m | Tee-Object -FilePath $log -Append | Out-Host }

Log '--- restart service ---'
Get-Process -Name 'FanControl.*' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) | Out-Null
Start-Sleep -Seconds 7

Log '--- configure channel 0 for auto regulation ---'
$settings = Invoke-RestMethod 'http://127.0.0.1:5080/api/settings'
$cpu = $settings.fans | Where-Object { $_.channel -eq 0 }
$cpu.mode = 'Auto'
$cpu.minPercent = 25
$cpu.criticalC = 95
$cpu.sources = @(@{ sensorName = 'CPU_Tctl_Value'; thresholdC = 70; bandC = 0 })

$body = $settings | ConvertTo-Json -Depth 12
try {
    $saved = Invoke-RestMethod 'http://127.0.0.1:5080/api/settings' -Method Put -Body $body -ContentType 'application/json'
    Log ("  saved. channel 0 mode=" + ($saved.fans | Where-Object { $_.channel -eq 0 }).mode)
}
catch { Log ("  PUT failed: " + $_.Exception.Message) }

Log '--- sampling channel 0 every 12 s ---'
Log '  время   duty   hottest  failsafe  причина'
for ($i = 0; $i -lt 8; $i++) {
    Start-Sleep -Seconds 12
    try {
        $status = Invoke-RestMethod 'http://127.0.0.1:5080/api/status'
        $fan = $status.fans | Where-Object { $_.channel -eq 0 }
        Log ("  t+{0,3}s  {1,4}%  {2,7}  {3,-8}  {4}" -f (($i + 1) * 12), $fan.dutyPercent, $fan.reason, $fan.failsafe, '')
    }
    catch { Log ("  poll failed: " + $_.Exception.Message) }
}

Log ''
Log '--- control log (last 12 lines) ---'
$csv = Get-ChildItem (Join-Path $env:ProgramData 'FanControl\logs') -Filter 'control-*.csv' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime | Select-Object -Last 1
if ($csv) {
    Log ("  file: " + $csv.FullName)
    Get-Content $csv.FullName -Tail 12 | ForEach-Object { Log ("  " + $_) }
}
else { Log '  журнал не найден' }

Log ''
Log '--- settings file ---'
Get-Content (Join-Path $env:ProgramData 'FanControl\settings.json') -TotalCount 20 | ForEach-Object { Log ("  " + $_) }
Log '=== done ==='
