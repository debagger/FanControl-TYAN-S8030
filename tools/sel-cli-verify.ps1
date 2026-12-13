# Live verification of FanControl.Cli sel against the real BMC (read-only).
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'src\FanControl.Cli\bin\Release\net10.0-windows\FanControl.Cli.exe'
$out = Join-Path $root 'publish\sel-cli-verify.txt'
Set-Content -Path $out -Value ("=== sel-cli-verify {0:o} ===" -f (Get-Date)) -Encoding UTF8
'--- sel info ---' | Add-Content -Path $out -Encoding UTF8
& $exe sel info 2>&1 | Add-Content -Path $out -Encoding UTF8
"--- sel info exit: $LASTEXITCODE ---" | Add-Content -Path $out -Encoding UTF8
'--- sel list 20 ---' | Add-Content -Path $out -Encoding UTF8
& $exe sel list 20 2>&1 | Add-Content -Path $out -Encoding UTF8
"--- sel list exit: $LASTEXITCODE ---" | Add-Content -Path $out -Encoding UTF8