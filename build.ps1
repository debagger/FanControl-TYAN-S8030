# Builds the distributable application folder:
#   web  ->  Vue build into the service wwwroot
#   service + tray  ->  two self-contained exes into one directory
#   README.md  ->  installation guide next to the exe and one level above
#
# Both exes must sit side by side: the tray looks for the service next to
# itself, and only then the "Install service" item is active in its menu.
#
# The result requires no .NET, no Node, no Visual C++ Redistributable on the target machine.
#
#   .\build.ps1                 # full build into publish\app
#   .\build.ps1 -SkipFrontend   # reuse the already built UI
#   .\build.ps1 -Output D:\dist\fancontrol

[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [string]$Output,

    [switch]$SkipFrontend
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Step([string]$text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Fail([string]$text) { Write-Host "ERROR: $text" -ForegroundColor Red; exit 1 }

if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $PSScriptRoot 'publish\app'
}

$web = Join-Path $PSScriptRoot 'web'
$service = Join-Path $PSScriptRoot 'src\FanControl.Service\FanControl.Service.csproj'
$tray = Join-Path $PSScriptRoot 'src\FanControl.Tray\FanControl.Tray.csproj'
$readme = Join-Path $PSScriptRoot 'docs\installation.md'

if (-not $SkipFrontend) {
    Step 'UI: npm ci + build'
    Push-Location $web
    try {
        & npm ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { Fail 'npm ci' }
        & npm run build
        if ($LASTEXITCODE -ne 0) { Fail 'npm run build' }
    }
    finally { Pop-Location }
}

Step "cleaning $Output"
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
New-Item -ItemType Directory -Path $Output -Force | Out-Null

Step 'publishing the service'
& dotnet publish $service -c $Configuration -r win-x64 --self-contained true -o $Output --nologo
if ($LASTEXITCODE -ne 0) { Fail 'service publish' }

Step 'publishing the tray'
& dotnet publish $tray -c $Configuration -r win-x64 --self-contained true -o $Output --nologo
if ($LASTEXITCODE -ne 0) { Fail 'tray publish' }

Step 'copying README'
if (-not (Test-Path $readme)) { Fail "not found: $readme" }

# The copies are written in UTF-8 with BOM: the guide is opened in Notepad and read from
# PowerShell, and without a BOM they show Cyrillic as garbage.
$readmeText = [System.IO.File]::ReadAllText($readme, [System.Text.Encoding]::UTF8)
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
[System.IO.File]::WriteAllText((Join-Path $Output 'README.md'), $readmeText, $utf8Bom)

# The same file one level up: publish\README.md stays in place when
# publish\app is rebuilt from scratch.
$parent = Split-Path $Output -Parent
if (-not [string]::IsNullOrWhiteSpace($parent) -and (Test-Path $parent)) {
    [System.IO.File]::WriteAllText((Join-Path $parent 'README.md'), $readmeText, $utf8Bom)
}

Step 'checking the content'
$required = @(
    'FanControl.Service.exe',
    'FanControl.Tray.exe',
    'wwwroot\index.html',
    'appsettings.json',
    'README.md',
    'coreclr.dll',
    'hostfxr.dll'
)

$missing = @($required | Where-Object { -not (Test-Path (Join-Path $Output $_)) })
if ($missing.Count -gt 0) { Fail ('missing: ' + ($missing -join ', ')) }

$files = Get-ChildItem $Output -Recurse -File
$sizeMb = [math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 1)

Write-Host ''
Write-Host ("DONE: {0} files, {1} MB" -f $files.Count, $sizeMb) -ForegroundColor Green
Write-Host ("Folder: {0}" -f (Resolve-Path $Output))
Write-Host ''
Write-Host 'Run: FanControl.Tray.exe from this folder.'
Write-Host 'First time: tray menu -> "Install service...", then "Start service".'