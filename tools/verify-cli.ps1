#requires -RunAsAdministrator
$exe = Join-Path $PSScriptRoot '..\src\FanControl.Cli\bin\Release\net10.0-windows\FanControl.Cli.exe'
$log = Join-Path $PSScriptRoot 'verify-cli.log'
"=== verify-cli $(Get-Date -Format o) ===" | Set-Content -Path $log -Encoding UTF8

function Run([string[]]$arguments) {
    ("`n$ FanControl.Cli " + ($arguments -join ' ')) | Tee-Object -FilePath $log -Append | Out-Host
    $out = & $exe @arguments 2>&1 | Out-String
    $out | Tee-Object -FilePath $log -Append | Out-Host
    ("  exit=" + $LASTEXITCODE) | Tee-Object -FilePath $log -Append | Out-Host
}

Run @('devid')
Run @('sensors', 'fan')
Run @('sensors', 'temp')
