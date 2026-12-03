#requires -RunAsAdministrator
<#
  Test 2 - does the BMC override our duty writes, and which channel drives which fan?

  Method: instead of one write, re-assert the duty every 250 ms for ~10 s
  (the "hold_interval" trick) and sample RPM. If RPM moves, the BMC was
  overwriting us and we can win by re-asserting.

  Every phase ends by commanding 100% so nothing is left under-cooled.
#>

$script:logPath = Join-Path $PSScriptRoot 'test2.log'
"=== test2 $(Get-Date -Format o) ===" | Set-Content -Path $script:logPath -Encoding UTF8

function Log([string]$m) { $m | Tee-Object -FilePath $script:logPath -Append | Out-Host }
function Hex($b) { if (-not $b) { return '' }; (($b | ForEach-Object { '{0:X2}' -f $_ }) -join ' ') }

$script:inst = $null
function Call {
    param([string]$Name, [byte]$NetFn, [byte]$Cmd, [byte[]]$Data = @(), [bool]$Quiet = $false)
    try {
        if (-not $script:inst) {
            $script:inst = Get-CimInstance -Namespace root\wmi -ClassName Microsoft_IPMI -ErrorAction Stop | Select-Object -First 1
        }
        $a = @{
            NetworkFunction = $NetFn; Command = $Cmd; Lun = [byte]0
            ResponderAddress = [byte]0x20
            RequestData = $Data; RequestDataSize = [uint32]$Data.Length
        }
        $r = Invoke-CimMethod -InputObject $script:inst -MethodName RequestResponse -Arguments $a -ErrorAction Stop
        if (-not $Quiet) { Log ("  {0,-30} CC=0x{1:X2}" -f $Name, $r.CompletionCode) }
        return $r
    }
    catch { if (-not $Quiet) { Log ("  {0,-30} EXCEPTION: {1}" -f $Name, $_.Exception.Message) }; return $null }
}

function Rpms {
    $o = @{}
    foreach ($p in 'CPU_FAN*', 'SYS_FAN_1*', 'SYS_FAN_2*', 'SYS_FAN_3*', 'SYS_FAN_4*') {
        $s = Get-CimInstance -Namespace root\hardware -ClassName CIM_NumericSensor -ErrorAction SilentlyContinue |
            Where-Object { $_.ElementName -like $p } | Select-Object -First 1
        $key = ($p -replace '\*', '')
        if ($s -and $null -ne $s.CurrentReading) {
            $o[$key] = [math]::Round(([double]$s.CurrentReading * [math]::Pow(10, [int]$s.UnitModifier)), 0)
        } else { $o[$key] = -1 }
    }
    return $o
}

function Show([string]$tag) {
    $r = Rpms
    Log ("  {0,-18} CPU={1,5} S1={2,5} S2={3,5} S3={4,5} S4={5,5}" -f $tag, $r['CPU_FAN'], $r['SYS_FAN_1'], $r['SYS_FAN_2'], $r['SYS_FAN_3'], $r['SYS_FAN_4'])
    return $r
}

function Hammer([int]$pwm, [int]$mode, [int]$duty, [int]$seconds) {
    $payload = [byte[]]@(0xFD, 0x19, 0x00, [byte]$pwm, [byte]$mode, [byte]$duty)
    $deadline = (Get-Date).AddSeconds($seconds)
    $samples = @()
    $n = 0
    while ((Get-Date) -lt $deadline) {
        [void](Call -Name 'set' -NetFn 0x2E -Cmd 0x44 -Data $payload -Quiet $true)
        Start-Sleep -Milliseconds 250
        $n++
        if (($n % 8) -eq 0) { $samples += (Show ("t+{0}s" -f [int]($n / 4))) }
    }
    return $samples
}

try {
    Log "--- current state ---"
    $base = Show 'baseline'

    foreach ($ph in @(
        @{ pwm = 0; mode = 1; note = 'channel 0 @25% (CPU_FAN?)' },
        @{ pwm = 2; mode = 1; note = 'channel 2 @25% (SYS_FAN_1?)' },
        @{ pwm = 4; mode = 1; note = 'channel 4 @25% (SYS_FAN_3?)' },
        @{ pwm = 2; mode = 0; note = 'channel 2 @25% with mode byte 0x00' }
    )) {
        Log ""
        Log ("--- hammer " + $ph.note + " for 10 s, re-asserting every 250 ms ---")
        $samples = Hammer -pwm $ph.pwm -mode $ph.mode -duty 25 -seconds 10
        Log "  restoring 100% on that channel"
        [void](Call -Name ("restore pwm=$($ph.pwm)") -NetFn 0x2E -Cmd 0x44 `
            -Data ([byte[]]@(0xFD, 0x19, 0x00, [byte]$ph.pwm, 0x01, 0x64)))
        Start-Sleep -Seconds 6
        [void](Show 'after restore')
    }

    Log ""
    Log "--- final state ---"
    [void](Show 'final')
    Log "=== done ==="
}
catch { Log ("FATAL: " + $_.Exception.Message); Log ($_.ScriptStackTrace) }
