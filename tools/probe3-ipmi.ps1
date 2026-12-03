#requires -RunAsAdministrator
<#
  Probe 3 - Tyan S8030GM2NE in-band IPMI.

  READ-ONLY: only "get" style commands. No fan duty is ever written.

  Goals:
    1. SDR repository reservation + why Get SDR returns 0xC7
    2. Full sensor-number scan via Get Sensor Reading
    3. OEM fan PWM read probes (safe, read-only variants)
    4. IPMI CIM provider (root\hardware) sensor enumeration
#>

$script:logPath = Join-Path $PSScriptRoot 'probe3-ipmi.log'
"=== probe3 $(Get-Date -Format o) ===" | Set-Content -Path $script:logPath -Encoding UTF8

function Log([string]$m) { $m | Tee-Object -FilePath $script:logPath -Append | Out-Host }
function Hex($b) { if (-not $b) { return '' }; (($b | ForEach-Object { '{0:X2}' -f $_ }) -join ' ') }
function Get-Inst { Get-CimInstance -Namespace root\wmi -ClassName Microsoft_IPMI -ErrorAction Stop | Select-Object -First 1 }

$script:inst = $null
function Call {
    param([string]$Name, [byte]$NetFn, [byte]$Cmd, [byte[]]$Data = @(), [bool]$Quiet = $false)
    try {
        if (-not $script:inst) { $script:inst = Get-Inst }
        $a = @{
            NetworkFunction  = $NetFn
            Command          = $Cmd
            Lun              = [byte]0
            ResponderAddress = [byte]0x20
            RequestData      = $Data
            RequestDataSize  = [uint32]$Data.Length
        }
        $r = Invoke-CimMethod -InputObject $script:inst -MethodName RequestResponse -Arguments $a -ErrorAction Stop
        if (-not $Quiet) {
            Log ("  {0,-44} CC=0x{1:X2} [{2}]" -f $Name, $r.CompletionCode, (Hex $r.ResponseData))
        }
        return $r
    }
    catch {
        if (-not $Quiet) { Log ("  {0,-44} EXCEPTION: {1}" -f $Name, $_.Exception.Message) }
        return $null
    }
}

try {
    Log "--- 1. Reserve SDR Repository (0x0A/0x22) ---"
    $resvId = [byte[]]@(0x00, 0x00)
    $rv = Call -Name 'Reserve SDR Repository' -NetFn 0x0A -Cmd 0x22
    if ($rv -and $rv.CompletionCode -eq 0 -and $rv.ResponseData.Count -ge 3) {
        $resvId = [byte[]]@($rv.ResponseData[1], $rv.ResponseData[2])
        Log ("  reservation id = 0x{0:X2}{1:X2}" -f $resvId[1], $resvId[0])
    }

    Log ""
    Log "--- 2. Get SDR (0x0A/0x21) - request shape matrix ---"
    $variants = @(
        @{ n = '6B resv+rec0+off0+cntFF'; d = [byte[]]@($resvId[0], $resvId[1], 0x00, 0x00, 0x00, 0xFF) },
        @{ n = '6B resv+rec0+off0+cnt00'; d = [byte[]]@($resvId[0], $resvId[1], 0x00, 0x00, 0x00, 0x00) },
        @{ n = '6B resv+rec0+off0+cnt40'; d = [byte[]]@($resvId[0], $resvId[1], 0x00, 0x00, 0x00, 0x40) },
        @{ n = '6B zeros+cntFF';          d = [byte[]]@(0x00, 0x00, 0x00, 0x00, 0x00, 0xFF) },
        @{ n = '4B resv+rec0';            d = [byte[]]@($resvId[0], $resvId[1], 0x00, 0x00) },
        @{ n = '5B resv+rec0+off0';       d = [byte[]]@($resvId[0], $resvId[1], 0x00, 0x00, 0x00) },
        @{ n = '7B resv+rec0+off0+cntFF+0'; d = [byte[]]@($resvId[0], $resvId[1], 0x00, 0x00, 0x00, 0xFF, 0x00) }
    )
    foreach ($v in $variants) {
        Call -Name $v.n -NetFn 0x0A -Cmd 0x21 -Data $v.d
    }

    Log ""
    Log "--- 3. Get SDR by sensor/repository alternates ---"
    Call -Name '0x0A/0x23 ???' -NetFn 0x0A -Cmd 0x23 -Data ([byte[]]@(0x00, 0x00, 0x00, 0x00, 0x00, 0xFF))
    Call -Name '0x0A/0x24 ???' -NetFn 0x0A -Cmd 0x24 -Data ([byte[]]@(0x00, 0x00, 0x00, 0x00, 0x00, 0xFF))

    Log ""
    Log "--- 4. sensor scan: Get Sensor Reading (0x04/0x2D) nums 0x00-0x60 ---"
    $found = New-Object System.Collections.ArrayList
    for ($sn = 0x00; $sn -le 0x60; $sn++) {
        $r = Call -Name ("sensor 0x{0:X2}" -f $sn) -NetFn 0x04 -Cmd 0x2D -Data ([byte[]]@([byte]$sn)) -Quiet $true
        if ($r -and $r.CompletionCode -eq 0) {
            [void]$found.Add([pscustomobject]@{ Num = $sn; Data = $r.ResponseData })
            Log ("  sensor 0x{0:X2}  reading=0x{1:X2} ({2,4})  status=0x{3:X2}  thresholds=0x{4:X2}" -f `
                $sn, $r.ResponseData[1], $r.ResponseData[1], `
                $(if ($r.ResponseData.Count -gt 2) { $r.ResponseData[2] } else { 0 }), `
                $(if ($r.ResponseData.Count -gt 3) { $r.ResponseData[3] } else { 0 }))
        }
    }
    Log ("  sensors responding: " + $found.Count)

    Log ""
    Log "--- 5. OEM fan PWM read probes (no writes) ---"
    foreach ($pwm in 0, 1, 2, 3, 4, 5) {
        Call -Name ("OEM-A 0x2E/0x05 read pwm=$pwm") -NetFn 0x2E -Cmd 0x05 -Data ([byte[]]@(0xFD, 0x19, 0x00, [byte]$pwm, 0xFE))
    }
    foreach ($pwm in 0, 2) {
        Call -Name ("OEM-B 0x2E/0x44 probe pwm=$pwm") -NetFn 0x2E -Cmd 0x44 -Data ([byte[]]@(0xFD, 0x19, 0x00, [byte]$pwm, 0x00))
    }

    Log ""
    Log "--- 6. IPMI CIM provider (root\hardware) ---"
    $sens = Get-CimInstance -Namespace root\hardware -ClassName CIM_NumericSensor -ErrorAction SilentlyContinue
    Log ("  CIM_NumericSensor instances: " + @($sens).Count)
    foreach ($s in $sens) {
        Log ("   {0,-28} val={1,-8} unit={2} mod={3}" -f $s.ElementName, $s.CurrentReading, $s.BaseUnits, $s.UnitModifier)
    }

    Log ""
    Log "=== done ==="
}
catch {
    Log ("FATAL: " + $_.Exception.Message)
    Log ($_.ScriptStackTrace)
}
