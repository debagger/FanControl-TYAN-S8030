#requires -RunAsAdministrator
<#
  Test 3 - two goals in one elevated run:

  A. Dump every SDR record (raw) so the sensor catalogue can be decoded
     offline without another elevation prompt.
  B. Decide which telemetry is LIVE:
       - raw IPMI  Get Sensor Reading (0x04/0x2D) on sensor numbers 0x60..0x6F
       - WMI/CIM   CIM_NumericSensor CPU_FAN / SYS_FAN_1
     sampled every 2 s while channel 0 + 2 are held at 25% duty.

  Restores 100% on those channels in a finally block.
#>

$script:logPath  = Join-Path $PSScriptRoot 'test3.log'
$script:sdrPath  = Join-Path $PSScriptRoot 'sdr-dump.txt'
"=== test3 $(Get-Date -Format o) ===" | Set-Content -Path $script:logPath -Encoding UTF8
"" | Set-Content -Path $script:sdrPath -Encoding UTF8

function Log([string]$m) { $m | Tee-Object -FilePath $script:logPath -Append | Out-Host }
function Hex($b) { if (-not $b) { return '' }; (($b | ForEach-Object { '{0:X2}' -f $_ }) -join ' ') }

$script:inst = $null
function Call {
    param([byte]$NetFn, [byte]$Cmd, [byte[]]$Data = @())
    try {
        if (-not $script:inst) {
            $script:inst = Get-CimInstance -Namespace root\wmi -ClassName Microsoft_IPMI -ErrorAction Stop | Select-Object -First 1
        }
        $a = @{
            NetworkFunction = $NetFn; Command = $Cmd; Lun = [byte]0
            ResponderAddress = [byte]0x20
            RequestData = $Data; RequestDataSize = [uint32]$Data.Length
        }
        return Invoke-CimMethod -InputObject $script:inst -MethodName RequestResponse -Arguments $a -ErrorAction Stop
    }
    catch { return $null }
}

function Set-Duty([int]$pwm, [int]$duty) {
    return Call -NetFn 0x2E -Cmd 0x44 -Data ([byte[]]@(0xFD, 0x19, 0x00, [byte]$pwm, 0x01, [byte]$duty))
}

function RawSensor([int]$num) {
    $r = Call -NetFn 0x04 -Cmd 0x2D -Data ([byte[]]@([byte]$num))
    if ($r -and $r.CompletionCode -eq 0) { return $r.ResponseData }
    return $null
}

function CimFan([string]$like) {
    $s = Get-CimInstance -Namespace root\hardware -ClassName CIM_NumericSensor -ErrorAction SilentlyContinue |
        Where-Object { $_.ElementName -like $like } | Select-Object -First 1
    if (-not $s -or $null -eq $s.CurrentReading) { return $null }
    return [int]$s.CurrentReading
}

try {
    Log "--- A. SDR dump (netfn 0x0A cmd 0x23, one record per call) ---"
    $sdrLines = New-Object System.Collections.ArrayList
    for ($id = 0; $id -lt 90; $id++) {
        $req = [byte[]]@(0x00, 0x00, [byte]($id -band 0xFF), [byte](($id -shr 8) -band 0xFF), 0x00, 0xFF)
        $r = Call -NetFn 0x0A -Cmd 0x23 -Data $req
        if (-not $r) { continue }
        if ($r.CompletionCode -ne 0) {
            if ($id -gt 0) { break }
            continue
        }
        [void]$sdrLines.Add(("id={0,3} :: {1}" -f $id, (Hex $r.ResponseData)))
    }
    $sdrLines | Set-Content -Path $script:sdrPath -Encoding UTF8
    Log ("  records dumped: " + $sdrLines.Count + " -> " + $script:sdrPath)

    Log ""
    Log "--- B. live telemetry under sustained 25% duty ---"
    Log ("  {0,-8} {1,-6} {2,-6} | raw fan sensors 0x60..0x6F" -f 'phase', 'CPU', 'S1')
    $base = @{ CPU = (CimFan 'CPU_FAN*'); S1 = (CimFan 'SYS_FAN_1*') }
    Log ("  {0,-8} {1,-6} {2,-6}" -f 'base', $base.CPU, $base.S1)

    $rows = New-Object System.Collections.ArrayList
    $deadline = (Get-Date).AddSeconds(24)
    $i = 0
    while ((Get-Date) -lt $deadline) {
        [void](Set-Duty 0 25)
        [void](Set-Duty 2 25)
        Start-Sleep -Milliseconds 700
        $raw = @()
        for ($sn = 0x60; $sn -le 0x6F; $sn++) {
            $rr = RawSensor $sn
            if ($rr -and $rr.Count -gt 1) { $raw += ('{0:X2}:{1:X2}' -f $sn, $rr[1]) } else { $raw += ('{0:X2}:--' -f $sn) }
        }
        $cpu = CimFan 'CPU_FAN*'
        $s1 = CimFan 'SYS_FAN_1*'
        $line = ("  t+{0,2}s   {1,-6} {2,-6} | {3}" -f ($i * 2), $cpu, $s1, ($raw -join ' '))
        Log $line
        [void]$rows.Add(@{ cpu = $cpu; s1 = $s1; raw = ($raw -join ' ') })
        Start-Sleep -Milliseconds 1300
        $i++
    }
}
finally {
    Log ""
    Log "--- restoring 100% on channels 0 and 2 ---"
    foreach ($p in 0, 2) {
        $r = Set-Duty $p 100
        Log ("  pwm={0} -> CC=0x{1:X2}" -f $p, $(if ($r) { $r.CompletionCode } else { 0xFF }))
    }
    Start-Sleep -Seconds 4
    Log ("  CPU=" + (CimFan 'CPU_FAN*') + "  S1=" + (CimFan 'SYS_FAN_1*'))
    Log "=== done ==="
}
