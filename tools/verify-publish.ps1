#requires -RunAsAdministrator
<#
  Verifies the self-contained deployment: publish, then start the published copy
  and confirm the API and the UI answer. The published folder carries its own
  runtime, so nothing on the target machine has to be installed.
#>
$root = Split-Path $PSScriptRoot -Parent
$log = Join-Path $PSScriptRoot 'verify-publish.log'
"=== verify-publish $(Get-Date -Format o) ===" | Set-Content -Path $log -Encoding UTF8
function Log([string]$m) { $m | Tee-Object -FilePath $log -Append | Out-Host }

Log "--- stop any running instance ---"
Get-Process -Name 'FanControl.Service' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

$target = Join-Path $root 'publish\service'
Log "--- publish -> $target ---"
$out = & dotnet publish (Join-Path $root 'src\FanControl.Service\FanControl.Service.csproj') `
    -c Release -r win-x64 --self-contained true -o $target --nologo 2>&1
Log ($out | Select-Object -Last 8 | Out-String)

$sizeMb = [math]::Round(((Get-ChildItem $target -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)
Log ("--- published size: {0} MB, files: {1} ---" -f $sizeMb, (Get-ChildItem $target -Recurse -File).Count)

$wwwroot = Join-Path $target 'wwwroot'
Log ("--- wwwroot present: " + (Test-Path (Join-Path $wwwroot 'index.html')) + " ---")
Log ("--- bundled runtime (coreclr): " + (Test-Path (Join-Path $target 'coreclr.dll')) + " ---")
Log ("--- hostfxr present: " + (Test-Path (Join-Path $target 'hostfxr.dll')) + " ---")

Log "--- start published copy ---"
$proc = Start-Process -FilePath (Join-Path $target 'FanControl.Service.exe') -WorkingDirectory $target -PassThru
Start-Sleep -Seconds 8

try {
    $info = Invoke-RestMethod 'http://127.0.0.1:5080/api/info' -TimeoutSec 10
    Log ("  /api/info  ok, firmware=" + $info.firmware + "  ipmiAvailable=" + $info.ipmiAvailable)
    $sensors = Invoke-RestMethod 'http://127.0.0.1:5080/api/sensors' -TimeoutSec 15
    Log ("  /api/sensors ok, count=" + $sensors.Count)
    $page = Invoke-WebRequest 'http://127.0.0.1:5080/' -UseBasicParsing -TimeoutSec 10
    Log ("  / (UI) ok, status=" + $page.StatusCode + " length=" + $page.Content.Length)
}
catch { Log ("  FAILED: " + $_.Exception.Message) }

Log "--- stop published copy ---"
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
Log "=== done ==="
