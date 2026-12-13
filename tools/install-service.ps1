#requires -RunAsAdministrator
<#
  Installs FanControl as a proper Windows service.

  The service is copied out of the build output into Program Files: a running
  service must not live in a folder that the next build wipes, and SCM needs a
  stable path. Settings and logs stay in %ProgramData%\FanControl and survive
  reinstalls.

  Also registers a logon shortcut for the tray, so the icon comes back after a
  restart without anyone touching the mouse.

    tools\install-service.ps1
    tools\install-service.ps1 -Source D:\dist\fancontrol -Target 'D:\Apps\FanControl'

  Inside a release package the script sits at the archive root next to app\,
  so plain "run as administrator" installs that package in place.
#>
param(
    [string]$Source,
    [string]$Target = (Join-Path $env:ProgramFiles 'FanControl'),
    [string]$ServiceName = 'FanControlService',
    [switch]$SkipTrayAutostart
)

$ErrorActionPreference = 'Stop'

# Inside a release package the distribution sits in app\ next to this script;
# inside a source checkout it is publish\app one level above tools\.
if (-not $Source) {
    $nextToScript = Join-Path $PSScriptRoot 'app'
    if (Test-Path (Join-Path $nextToScript 'FanControl.Service.exe')) {
        $Source = $nextToScript
    } else {
        $Source = Join-Path (Split-Path $PSScriptRoot -Parent) 'publish\app'
    }
}

function Step([string]$text) { Write-Host "`n== $text" -ForegroundColor Cyan }

Step 'stop running instances'
Get-Process -Name 'FanControl.Service', 'FanControl.Tray' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

Step 'remove previous registration'
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    if ($existing.Status -ne 'Stopped') {
        Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }
    & sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

Step "copy package to $Target"
if (-not (Test-Path $Source)) { throw "package not found: $Source" }
if (-not (Test-Path (Join-Path $Source 'FanControl.Service.exe'))) { throw "no service executable in $Source" }

if (Test-Path $Target) { Remove-Item $Target -Recurse -Force }
New-Item -ItemType Directory -Path $Target -Force | Out-Null
Copy-Item (Join-Path $Source '*') $Target -Recurse -Force

$serviceExe = Join-Path $Target 'FanControl.Service.exe'
$trayExe = Join-Path $Target 'FanControl.Tray.exe'

Step 'register service (auto start, restart on failure)'
$quoted = '"' + $serviceExe + '"'
& sc.exe create $ServiceName binPath= $quoted start= auto DisplayName= 'FanControl - fan control for TYAN S8030' | Out-Null
& sc.exe description $ServiceName 'Adaptive fan control over in-band IPMI (KCS 0xCA2).' | Out-Null
& sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

Step 'start service'
& sc.exe start $ServiceName | Out-Null

if (-not $SkipTrayAutostart) {
    Step 'logon shortcut for the tray'
    $startup = [Environment]::GetFolderPath('Startup')
    $link = Join-Path $startup 'FanControl.lnk'

    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($link)
    $shortcut.TargetPath = $trayExe
    $shortcut.WorkingDirectory = $Target
    $shortcut.Description = 'FanControl tray'
    $shortcut.Save()
    Write-Host ("shortcut: " + $link)
}

Step 'verification'
$listening = $false
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 500
    if (Get-NetTCPConnection -LocalPort 5080 -State Listen -ErrorAction SilentlyContinue) { $listening = $true; break }
}

Get-Service -Name $ServiceName | Select-Object Name, Status, StartType | Format-List | Out-String | Write-Host
& sc.exe qc $ServiceName | Select-String 'BINARY_PATH_NAME|START_TYPE|SERVICE_START_NAME' | ForEach-Object { Write-Host $_ }
Write-Host ("port 5080 listening: " + $listening)
Write-Host ("installed to: " + $Target)
