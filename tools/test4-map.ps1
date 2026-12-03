#requires -RunAsAdministrator
<#
  Test 4 - discover which OEM PWM channel drives which fan header.

  For each channel 1..5: hold 25% for ~8 s (re-asserted), sample fan RPM,
  then restore 100%. Channel 0 is already known to drive CPU_FAN.

  Only ever lowers duty briefly and always restores 100%.
#>

$script:logPath = Join-Path $PSScriptRoot 'test4.log'
"=== test4 $(Get-Date -Format o) ===" | Set-Content -Path $script:logPath -Encoding UTF8
function Log([string]$m) { $m | Tee-Object -FilePath $script:logPath -Append | Out-Host }

$script:inst = $null
function Call {
    param([byte]$NetFn, [byte]$Cmd, [byte[]]$Data = @())
    try {
        if (-not $script:inst) {
            $script:inst = Get-CimInstance -Namespace root\wmi -ClassName Microsoft_IPMI -ErrorAction Stop | Select-Object -First 1
        }
        $a = @{ NetworkFunction = $NetFn; Command = $Cmd; Lun = [byte]0; ResponderAddress = [byte]0x20
                RequestData = $Data; RequestDataSize = [uint32]$Data.Length }
        return Invoke-CimMethod -InputObject $script:inst -MethodName RequestResponse -Arguments $a -ErrorAction Stop
    } catch { return $null }
}
function SetDuty([int]$p, [int]$d) { return Call -NetFn 0x2E -Cmd 0x44 -Data ([byte[]]@(0xFD, 0x19, 0x00, [byte]$p, 0x01, [byte]$d)) }

function Fans {
    $o = @{}
    foreach ($pair in @(@('CPU_FAN', 0x60), @('S1', 0x61), @('S2', 0x62), @('S3', 0x63), @('S4', 0x64), @('S5', 0x65))) {
        $r = Call -NetFn 0x04 -Cmd 0x2D -Data ([byte[]]@([byte]$pair[1]))
        if ($r -and $r.CompletionCode -eq 0 -and $r.ResponseData.Count -gt 1) {
            $o[$pair[0]] = [int]$r.ResponseData[1] * 138
        } else { $o[$pair[0]] = -1 }
    }
    return $o
}
function Show([string]$tag) {
    $f = Fans
    Log ("  {0,-12} CPU={1,5} S1={2,5} S2={3,5} S3={4,5} S4={5,5} S5={6,5}" -f $tag, $f['CPU_FAN'], $f['S1'], $f['S2'], $f['S3'], $f['S4'], $f['S5'])
    return $f
}

try {
    $base = Show 'baseline'
    Log ""
    foreach ($pwm in 1, 3, 4, 5) {
        Log ("--- channel {0} -> 25% for 8 s ---" -f $pwm)
        $end = (Get-Date).AddSeconds(8)
        while ((Get-Date) -lt $end) {
            [void](SetDuty $pwm 25)
            Start-Sleep -Milliseconds 900
        }
        Start-Sleep -Seconds 2
        $low = Show ("ch{0} @25%" -f $pwm)
        $moved = @()
        foreach ($k in 'CPU_FAN', 'S1', 'S2', 'S3', 'S4', 'S5') {
            if ($base[$k] -gt 0 -and $low[$k] -ne $base[$k]) { $moved += ("{0}: {1}->{2}" -f $k, $base[$k], $low[$k]) }
        }
        Log ("  moved: " + $(if ($moved.Count) { $moved -join ', ' } else { 'nothing' }))
        [void](SetDuty $pwm 100)
        Start-Sleep -Seconds 5
        [void](Show 'restored')
        Log ""
    }
    Log "--- final ---"
    [void](Show 'final')
    Log "=== done ==="
}
finally {
    foreach ($p in 0, 1, 2, 3, 4, 5) { [void](SetDuty $p 100) }
    Log "all channels commanded to 100%"
}
