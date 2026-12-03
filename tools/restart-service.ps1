#requires -RunAsAdministrator
<#
  Rebuilds and restarts the dev instance of the service.

  The running service locks its own DLLs, so it must be fully stopped before the
  build. A fixed sleep is not enough: the previous version raced the shutdown and
  failed with MSB3027, leaving the service down. This waits for the process to
  disappear and then for the port to open.

    tools\restart-service.ps1              # build + restart
    tools\restart-service.ps1 -SkipBuild   # restart only
#>
param([switch]$SkipBuild)

$ErrorActionPreference = 'Continue'

$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\FanControl.Service\FanControl.Service.csproj'
$out = Join-Path $root 'src\FanControl.Service\bin\Release\net10.0-windows'
$exe = Join-Path $out 'FanControl.Service.exe'

Get-Process -Name 'FanControl.Service' -ErrorAction SilentlyContinue | Stop-Process -Force

# Wait for the process to actually exit, otherwise the build hits locked files.
for ($i = 0; $i -lt 30; $i++) {
    if (-not (Get-Process -Name 'FanControl.Service' -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 500
}

if (Get-Process -Name 'FanControl.Service' -ErrorAction SilentlyContinue) {
    Write-Host 'service process did not stop' -ForegroundColor Red
    exit 1
}

if (-not $SkipBuild) {
    & dotnet build $project -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'build failed' -ForegroundColor Red
        exit 1
    }
}

if (-not (Test-Path $exe)) {
    Write-Host "missing $exe" -ForegroundColor Red
    exit 1
}

Start-Process -FilePath $exe -WorkingDirectory $out

# Wait for the port instead of guessing how long startup takes.
$listening = $false
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Milliseconds 500
    if (Get-NetTCPConnection -LocalPort 5080 -State Listen -ErrorAction SilentlyContinue) {
        $listening = $true
        break
    }
}

Write-Host ("service listening on 5080: " + $listening)
if (-not $listening) {
    Write-Host 'service did not start' -ForegroundColor Red
    exit 1
}
