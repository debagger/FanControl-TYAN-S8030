#requires -RunAsAdministrator
<#
  Rebuilds and restarts the dev instance of the service.

  Needed because the running service locks its own DLLs: without stopping it first
  the build fails with MSB3027. Also useful to pick up changes to wwwroot after a
  frontend build.

    tools\restart-service.ps1              # build + restart
    tools\restart-service.ps1 -SkipBuild   # restart only
#>
param([switch]$SkipBuild)

$ErrorActionPreference = 'Continue'

$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\FanControl.Service\FanControl.Service.csproj'
$out = Join-Path $root 'src\FanControl.Service\bin\Release\net10.0-windows'

Get-Process -Name 'FanControl.Service' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

if (-not $SkipBuild) {
    & dotnet build $project -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'build failed' -ForegroundColor Red
        exit 1
    }
}

Start-Process -FilePath (Join-Path $out 'FanControl.Service.exe') -WorkingDirectory $out
Start-Sleep -Seconds 7

$listening = [bool](Get-NetTCPConnection -LocalPort 5080 -State Listen -ErrorAction SilentlyContinue)
Write-Host ("service listening on 5080: " + $listening)
