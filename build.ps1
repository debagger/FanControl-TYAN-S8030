# Собирает распространяемую папку приложения:
#   web  ->  Vue-сборка в wwwroot службы
#   служба + трей  ->  два self-contained exe в один каталог
#   README.md  ->  инструкция по установке рядом с exe и уровнем выше
#
# Оба exe обязаны лежать рядом: трей ищет службу именно рядом с собой, по этому
# признаку активируется пункт «Установить службу» в его меню.
#
# Результат не требует на целевой машине ни .NET, ни Node, ни Visual C++ Redistributable.
#
#   .\build.ps1                 # полная сборка в publish\app
#   .\build.ps1 -SkipFrontend   # переиспользовать уже собранный UI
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
function Fail([string]$text) { Write-Host "ОШИБКА: $text" -ForegroundColor Red; exit 1 }

if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $PSScriptRoot 'publish\app'
}

$web = Join-Path $PSScriptRoot 'web'
$service = Join-Path $PSScriptRoot 'src\FanControl.Service\FanControl.Service.csproj'
$tray = Join-Path $PSScriptRoot 'src\FanControl.Tray\FanControl.Tray.csproj'
$readme = Join-Path $PSScriptRoot 'docs\installation.md'

if (-not $SkipFrontend) {
    Step 'интерфейс: npm ci + сборка'
    Push-Location $web
    try {
        & npm ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { Fail 'npm ci' }
        & npm run build
        if ($LASTEXITCODE -ne 0) { Fail 'npm run build' }
    }
    finally { Pop-Location }
}

Step "очистка $Output"
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
New-Item -ItemType Directory -Path $Output -Force | Out-Null

Step 'публикация службы'
& dotnet publish $service -c $Configuration -r win-x64 --self-contained true -o $Output --nologo
if ($LASTEXITCODE -ne 0) { Fail 'публикация службы' }

Step 'публикация трея'
& dotnet publish $tray -c $Configuration -r win-x64 --self-contained true -o $Output --nologo
if ($LASTEXITCODE -ne 0) { Fail 'публикация трея' }

Step 'копирование README'
if (-not (Test-Path $readme)) { Fail "не найден $readme" }

# Копии пишутся в UTF-8 с BOM: инструкцию открывают блокнотом и читают из PowerShell,
# а без BOM те показывают кириллицу мусором.
$readmeText = [System.IO.File]::ReadAllText($readme, [System.Text.Encoding]::UTF8)
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
[System.IO.File]::WriteAllText((Join-Path $Output 'README.md'), $readmeText, $utf8Bom)

# Тот же файл уровнем выше: publish\README.md остаётся на месте, когда
# publish\app пересобирается с нуля.
$parent = Split-Path $Output -Parent
if (-not [string]::IsNullOrWhiteSpace($parent) -and (Test-Path $parent)) {
    [System.IO.File]::WriteAllText((Join-Path $parent 'README.md'), $readmeText, $utf8Bom)
}

Step 'проверка содержимого'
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
if ($missing.Count -gt 0) { Fail ('отсутствуют: ' + ($missing -join ', ')) }

$files = Get-ChildItem $Output -Recurse -File
$sizeMb = [math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 1)

Write-Host ''
Write-Host ("ГОТОВО: {0} файлов, {1} МБ" -f $files.Count, $sizeMb) -ForegroundColor Green
Write-Host ("Папка: {0}" -f (Resolve-Path $Output))
Write-Host ''
Write-Host 'Запуск: FanControl.Tray.exe из этой папки.'
Write-Host 'Первый раз: меню трея -> «Установить службу…», затем «Запустить службу».'
