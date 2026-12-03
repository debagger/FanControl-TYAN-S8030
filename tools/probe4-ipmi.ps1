#requires -RunAsAdministrator
<#
  Probe 4 - Tyan S8030GM2NE.

  Structural OEM probing ONLY. Every OEM request below uses PWM channel id 0xFF
  (a channel that does not exist), so the BMC can only reject it - no real fan
  duty can change even if the command were accepted.

  Also dumps the full IPMI CIM sensor catalogue with scaled engineering values.
#>

$script:logPath = Join-Path $PSScriptRoot 'probe4-ipmi.log'
$script:jsonPath = Join-Path $PSScriptRoot 'sensors.json'
"=== probe4 $(Get-Date -Format o) ===" | Set-Content -Path $script:logPath -Encoding UTF8

function Log([string]$m) { $m | Tee-Object -FilePath $script:logPath -Append | Out-Host }
function Hex($b) { if (-not $b) { return '' }; (($b | ForEach-Object { '{0:X2}' -f $_ }) -join ' ') }
function Get-Inst { Get-CimInstance -Namespace root\wmi -ClassName Microsoft_IPMI -ErrorAction Stop | Select-Object -First 1 }

$script:inst = $null
function Call {
    param([string]$Name, [byte]$NetFn, [byte]$Cmd, [byte[]]$Data = @())
    try {
        if (-not $script:inst) { $script:inst = Get-Inst }
        $a = @{
            NetworkFunction = $NetFn; Command = $Cmd; Lun = [byte]0
            ResponderAddress = [byte]0x20
            RequestData = $Data; RequestDataSize = [uint32]$Data.Length
        }
        $r = Invoke-CimMethod -InputObject $script:inst -MethodName RequestResponse -Arguments $a -ErrorAction Stop
        Log ("  {0,-42} len={1} CC=0x{2:X2} [{3}]" -f $Name, $Data.Length, $r.CompletionCode, (Hex $r.ResponseData))
        return $r
    }
    catch { Log ("  {0,-42} EXCEPTION: {1}" -f $Name, $_.Exception.Message); return $null }
}

try {
    Log "--- 1. is request payload length faithful? ---"
    Log "  Get Sensor Reading legitimately takes 1 byte:"
    Call -Name 'GSR 1 byte [0x00]'            -NetFn 0x04 -Cmd 0x2D -Data ([byte[]]@(0x00))
    Call -Name 'GSR 2 bytes [0x00,0x41]'      -NetFn 0x04 -Cmd 0x2D -Data ([byte[]]@(0x00, 0x41))
    Log "  Get SDR 0x0A/0x23 accepted 6 bytes earlier; confirm length sensitivity:"
    Call -Name 'GetSDR23 6 bytes'             -NetFn 0x0A -Cmd 0x23 -Data ([byte[]]@(0x00, 0x00, 0x00, 0x00, 0x00, 0xFF))
    Call -Name 'GetSDR23 5 bytes'             -NetFn 0x0A -Cmd 0x23 -Data ([byte[]]@(0x00, 0x00, 0x00, 0x00, 0xFF))

    Log ""
    Log "--- 2. OEM variant B (0x2E/0x44) length sweep, channel 0xFF (nonexistent) ---"
    Log "  reference: FD 19 00 <pwm> 01 <duty>  = 6 payload bytes"
    Call -Name 'B len4  FD 19 00 FF'          -NetFn 0x2E -Cmd 0x44 -Data ([byte[]]@(0xFD, 0x19, 0x00, 0xFF))
    Call -Name 'B len5  FD 19 00 FF 01'       -NetFn 0x2E -Cmd 0x44 -Data ([byte[]]@(0xFD, 0x19, 0x00, 0xFF, 0x01))
    Call -Name 'B len6  FD 19 00 FF 01 64'    -NetFn 0x2E -Cmd 0x44 -Data ([byte[]]@(0xFD, 0x19, 0x00, 0xFF, 0x01, 0x64))
    Call -Name 'B len7  FD 19 00 FF 01 64 00' -NetFn 0x2E -Cmd 0x44 -Data ([byte[]]@(0xFD, 0x19, 0x00, 0xFF, 0x01, 0x64, 0x00))

    Log ""
    Log "--- 3. OEM variant A (0x2E/0x05) length sweep, channel 0xFF ---"
    Log "  reference: FD 19 00 <pwm> <duty|FE|FF>  = 5 payload bytes"
    Call -Name 'A len4  FD 19 00 FF'          -NetFn 0x2E -Cmd 0x05 -Data ([byte[]]@(0xFD, 0x19, 0x00, 0xFF))
    Call -Name 'A len5  FD 19 00 FF FE'       -NetFn 0x2E -Cmd 0x05 -Data ([byte[]]@(0xFD, 0x19, 0x00, 0xFF, 0xFE))
    Call -Name 'A len6  FD 19 00 FF FE 00'    -NetFn 0x2E -Cmd 0x05 -Data ([byte[]]@(0xFD, 0x19, 0x00, 0xFF, 0xFE, 0x00))

    Log ""
    Log "--- 4. CIM sensor catalogue (scaled) ---"
    $sens = Get-CimInstance -Namespace root\hardware -ClassName CIM_NumericSensor -ErrorAction Stop
    Log ("  instances: " + @($sens).Count)

    $unitName = @{ 2 = 'degC'; 5 = 'V'; 7 = 'W'; 19 = 'RPM'; 0 = '?' }
    $rows = New-Object System.Collections.ArrayList
    foreach ($s in $sens) {
        $m = 0
        if ($null -ne $s.UnitModifier) { $m = [int]$s.UnitModifier }
        $scale = [math]::Pow(10, $m)
        $val = $null
        if ($null -ne $s.CurrentReading) { $val = [double]$s.CurrentReading * $scale }
        $u = $s.BaseUnits
        $uname = if ($unitName.ContainsKey([int]$u)) { $unitName[[int]$u] } else { "unit$u" }
        [void]$rows.Add([pscustomobject]@{
            DeviceID  = $s.DeviceID
            Name      = $s.ElementName
            Raw       = $s.CurrentReading
            UnitMod   = $m
            Value     = if ($null -ne $val) { [math]::Round($val, 2) } else { $null }
            Unit      = $uname
            LoCrit    = $s.LowerThresholdCritical
            HiCrit    = $s.UpperThresholdCritical
            Health    = ($s.HealthState -join '')
            OpStatus  = ($s.OperationalStatus -join ',')
        })
    }
    $rows | Sort-Object Unit, Name | Format-Table -AutoSize | Out-String -Width 200 | ForEach-Object { Log $_ }
    $rows | ConvertTo-Json -Depth 4 | Set-Content -Path $script:jsonPath -Encoding UTF8
    Log ("  JSON written: " + $script:jsonPath)

    Log ""
    Log "--- 5. liveness: two reads 3 s apart (fan + temp) ---"
    $a1 = (Get-CimInstance -Namespace root\hardware -ClassName CIM_NumericSensor | Where-Object { $_.ElementName -eq 'CPU_FAN' }).CurrentReading
    Start-Sleep -Seconds 3
    $a2 = (Get-CimInstance -Namespace root\hardware -ClassName CIM_NumericSensor | Where-Object { $_.ElementName -eq 'CPU_FAN' }).CurrentReading
    Log ("  CPU_FAN raw: $a1 -> $a2")

    Log ""
    Log "=== done ==="
}
catch { Log ("FATAL: " + $_.Exception.Message); Log ($_.ScriptStackTrace) }
