#requires -RunAsAdministrator
<#
  Feasibility probe - Tyan S8030GM2NE, in-band IPMI over KCS (I/O 0xCA2).

  READ-ONLY. Never writes fan duty. Safe to run on a live system.

  Path: Windows IPMI driver (IPMIDrv.sys) -> WMI root\wmi:Microsoft_IPMI.
  This is the only host-side channel when the BMC LAN port is unreachable.
#>

$script:logPath = Join-Path $PSScriptRoot 'probe-ipmi.log'
"=== probe $(Get-Date -Format o) ===" | Set-Content -Path $script:logPath -Encoding UTF8

function Log([string]$msg) {
    $msg | Tee-Object -FilePath $script:logPath -Append | Out-Host
}

function Hex([byte[]]$b) {
    if (-not $b) { return '' }
    (($b | ForEach-Object { '{0:X2}' -f $_ }) -join ' ')
}

$script:inst = $null
function Get-IpmiInst {
    if (-not $script:inst) {
        $script:inst = Get-CimInstance -Namespace root\wmi -ClassName Microsoft_IPMI -ErrorAction Stop |
            Select-Object -First 1
    }
    return $script:inst
}

function Send-Ipmi {
    param(
        [byte]$NetFn,
        [byte]$Cmd,
        [byte[]]$Data = @(),
        [byte]$Responder = 0x20,
        [byte]$Lun = 0,
        [string]$Label = 'request'
    )
    try {
        $inst = Get-IpmiInst
        if (-not $inst) { throw 'no Microsoft_IPMI instance' }
        $a = @{
            NetworkFunction  = $NetFn
            Command          = $Cmd
            Lun              = $Lun
            ResponderAddress = $Responder
            RequestData      = [byte[]]$Data
            RequestDataSize  = [uint32]$Data.Length
        }
        $r = Invoke-CimMethod -InputObject $inst -MethodName RequestResponse -Arguments $a -ErrorAction Stop
        Log ("  {0,-32} CC=0x{1:X2}  data=[{2}]" -f $Label, $r.CompletionCode, (Hex $r.ResponseData))
        return $r
    }
    catch {
        Log ("  {0,-32} EXCEPTION: {1}" -f $Label, $_.Exception.Message)
        return $null
    }
}

function Get-SdrString([byte[]]$resp, [int]$startIdx) {
    $out = New-Object System.Text.StringBuilder
    for ($k = $startIdx; $k -lt $resp.Length; $k++) {
        if ($resp[$k] -eq 0) { break }
        [void]$out.Append([char]$resp[$k])
    }
    return $out.ToString()
}

try {
    Log "--- 0. context ---"
    $elev = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    Log ("  elevated        : $elev")
    Log ("  ipmi driver svc : " + (Get-Service IPMIDRV -ErrorAction SilentlyContinue).Status)

    Log ""
    Log "--- 1. channel smoke test: Get Device ID ---"
    $devid = Send-Ipmi -NetFn 0x06 -Cmd 0x01 -Label 'Get Device ID'

    if (-not $devid -or $devid.CompletionCode -ne 0 -or $devid.ResponseData.Count -lt 13) {
        Log ""
        Log "  >>> CHANNEL DEAD: BMC not reachable over KCS from this host."
        Log "=== done (channel unavailable) ==="
        return
    }

    $d = $devid.ResponseData
    Log ("  device id       : 0x{0:X2}" -f $d[0])
    Log ("  device revision : 0x{0:X2}" -f $d[1])
    Log ("  firmware rev    : {0}.{1}   (aux 0x{2:X2} -> 0x{3:X2})" -f $d[4], $d[5], $d[6], $d[7])
    Log ("  IPMI version    : 0x{0:X2}" -f $d[8])
    Log ("  manufacturer id : 0x{0:X2}{1:X2}{2:X2}" -f $d[10], $d[9], $d[8])
    Log ("  product id      : 0x{0:X2}{1:X2}" -f $d[11], $d[12])

    Log ""
    Log "--- 2. SDR repository info ---"
    $repo = Send-Ipmi -NetFn 0x0A -Cmd 0x20 -Label 'Get SDR Repo Info'
    if ($repo -and $repo.CompletionCode -eq 0 -and $repo.ResponseData.Count -ge 14) {
        $r = $repo.ResponseData
        Log ("  SDR records     : " + ($r[7] -bor ($r[8] -shl 8)))
        Log ("  free space      : " + ($r[9] -bor ($r[10] -shl 8)) + " bytes")
    }

    Log ""
    Log "--- 3. SDR walk: sensor catalogue ---"
    $resv = [byte[]]@(0, 0)
    $rid  = [byte[]]@(0, 0)
    $records = New-Object System.Collections.ArrayList

    for ($n = 0; $n -lt 150; $n++) {
        $req = [byte[]]@($resv[0], $resv[1], $rid[0], $rid[1], 0x00, 0xFF)
        $rec = Send-Ipmi -NetFn 0x0A -Cmd 0x21 -Data $req -Label ("Get SDR rec 0x{0:X2}{1:X2}" -f $rid[1], $rid[0])
        if (-not $rec -or $rec.CompletionCode -ne 0) { break }
        $resp = $rec.ResponseData
        if ($resp.Count -lt 7) { break }

        if ($n -eq 0) { $resv = [byte[]]@($resp[0], $resp[1]) }

        $nextId  = [byte[]]@($resp[0], $resp[1])
        $recType = $resp[3]
        $recLen  = $resp[4]
        $endIdx  = 4 + $recLen
        if ($resp.Count -le $endIdx) { break }

        $data = $resp[5..$endIdx]
        [void]$records.Add([pscustomobject]@{
            NextId = $nextId; Type = $recType; Len = $recLen; Data = $data; Resp = $resp; StrIdx = ($endIdx + 1)
        })

        if ($nextId[0] -eq 0xFF -and $nextId[1] -eq 0xFF) { break }
        $rid = $nextId
    }
    Log ("  records parsed  : " + $records.Count)

    Log ""
    Log "=== SENSOR CATALOGUE ==="
    Log ("  {0,-6} {1,-4} {2,-4} {3,-4} {4,-8} {5,-40}" -f 'num', 'type', 'unit', 'ent', 'kind', 'name')
    foreach ($r in $records) {
        if ($r.Type -ne 0x01 -and $r.Type -ne 0x02) { continue }
        $num  = $r.Data[2]
        $ent  = $r.Data[3]
        $styp = $r.Data[7]
        $unit = if ($r.Type -eq 0x01 -and $r.Data.Length -gt 21) { $r.Data[21] } else { 0xFF }
        $kind = switch ($styp) {
            0x01 { 'Temperature' }
            0x02 { 'Voltage' }
            0x03 { 'Current' }
            0x04 { 'Fan' }
            0x05 { 'Chassis' }
            0x07 { 'Processor' }
            0x08 { 'PowerSupply' }
            0x0C { 'Memory' }
            0x1B { 'BootErr' }
            0xC0 { 'OEM' }
            0xC1 { 'OEM' }
            0xC2 { 'OEM' }
            default { ('0x{0:X2}' -f $styp) }
        }
        $name = Get-SdrString $r.Resp $r.StrIdx
        Log ("  0x{0:X2}   0x{1:X2}   0x{2:X2}   0x{3:X2}   {4,-8} {5}" -f $num, $r.Type, $unit, $ent, $kind, $name)
    }

    Log ""
    Log "=== RAW SDR (for offline decode) ==="
    foreach ($r in $records) {
        $name = Get-SdrString $r.Resp $r.StrIdx
        Log ("  type=0x{0:X2} len={1,3}  {2}   | {3}" -f $r.Type, $r.Len, (Hex $r.Data), $name)
    }

    Log ""
    Log "--- 4. OEM fan command format probe (READ ONLY, no duty writes) ---"
    Log "  Tyan OEM magic: netfn 0x2E, payload FD 19 00"
    Log "  variant A (32MB BMC) read:  0x2E/0x05  FD 19 00 <pwm> FE"
    Log "  variant B (64MB BMC) set:   0x2E/0x44  FD 19 00 <pwm> 01 <duty>   (write, NOT probed)"
    foreach ($pwm in 0, 2, 3, 4, 5) {
        Send-Ipmi -NetFn 0x2E -Cmd 0x05 -Data ([byte[]]@(0xFD, 0x19, 0x00, [byte]$pwm, 0xFE)) -Label ("OEM-A read duty pwm=$pwm")
    }

    Log ""
    Log "=== done (channel alive) ==="
}
catch {
    Log ("FATAL: " + $_.Exception.Message)
    Log ($_.ScriptStackTrace)
}
