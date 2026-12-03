#requires -RunAsAdministrator
$log = Join-Path $PSScriptRoot 'install-dotnet10.log'
"=== install .NET 10 SDK $(Get-Date -Format o) ===" | Set-Content -Path $log -Encoding UTF8

function Log([string]$m) { $m | Tee-Object -FilePath $log -Append | Out-Host }

Log "--- winget version ---"
Log (& winget --version 2>&1 | Out-String)

Log "--- installing Microsoft.DotNet.SDK.10 (machine scope, silent) ---"
$out = & winget install --id Microsoft.DotNet.SDK.10 --exact `
    --accept-package-agreements --accept-source-agreements `
    --scope machine --silent --disable-interactivity 2>&1
$code = $LASTEXITCODE
Log ($out | Out-String)
Log ("winget exit code: " + $code)

Log "--- resulting SDKs ---"
Log (& dotnet --list-sdks 2>&1 | Out-String)
Log "=== done ==="
