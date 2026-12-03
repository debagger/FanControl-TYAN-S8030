#requires -RunAsAdministrator
<#
  Diagnostic: find the correct way to pass a non-empty RequestData array
  through root\wmi:Microsoft_IPMI.RequestResponse.

  READ-ONLY. Only benign "read" commands are sent.

  Discriminator:
    Get Sensor Reading (0x04/0x2D) with 1 byte of payload.
      - payload IS delivered  -> CC 0x00 or 0xCB (sensor not present)
      - payload is DROPPED    -> CC 0xC7 (request data length invalid)
#>

$script:logPath = Join-Path $PSScriptRoot 'probe2-ipmi.log'
"=== probe2 $(Get-Date -Format o) ===" | Set-Content -Path $script:logPath -Encoding UTF8

function Log([string]$m) { $m | Tee-Object -FilePath $script:logPath -Append | Out-Host }

function Hex($b) {
    if (-not $b) { return '' }
    (($b | ForEach-Object { '{0:X2}' -f $_ }) -join ' ')
}

function Get-Inst { Get-CimInstance -Namespace root\wmi -ClassName Microsoft_IPMI -ErrorAction Stop | Select-Object -First 1 }

function Try-Call {
    param(
        [string]$Name,
        [byte]$NetFn,
        [byte]$Cmd,
        $Data,
        [byte]$Lun = 0,
        [byte]$Responder = 0x20
    )
    try {
        $inst = Get-Inst
        $size = 0
        if ($null -ne $Data) { $size = $Data.Length }
        $a = @{
            NetworkFunction  = $NetFn
            Command          = $Cmd
            Lun              = $Lun
            ResponderAddress = $Responder
            RequestData      = $Data
            RequestDataSize  = [uint32]$size
        }
        $r = Invoke-CimMethod -InputObject $inst -MethodName RequestResponse -Arguments $a -ErrorAction Stop
        Log ("  {0,-46} CC=0x{1:X2} size={2,-3} data=[{3}]" -f $Name, $r.CompletionCode, $r.ResponseDataSize, (Hex $r.ResponseData))
        return $r
    }
    catch {
        Log ("  {0,-46} EXCEPTION: {1}" -f $Name, $_.Exception.Message)
        return $null
    }
}

try {
    Log "--- A. baseline: zero-length request ---"
    $null1 = Try-Call -Name 'Get Device ID (0 bytes)' -NetFn 0x06 -Cmd 0x01 -Data ([byte[]]@())

    Log ""
    Log "--- B. discriminator: 1-byte payload, several marshalling styles ---"
    Try-Call -Name 'GetSensorReading [0x00] cast byte[]' -NetFn 0x04 -Cmd 0x2D -Data ([byte[]]@(0x00))
    Try-Call -Name 'GetSensorReading [0x00] uint8[]' -NetFn 0x04 -Cmd 0x2D -Data ([uint8[]]@(0x00))
    Try-Call -Name 'GetSensorReading [0x00] plain object[]' -NetFn 0x04 -Cmd 0x2D -Data @(0)
    Try-Call -Name 'GetSensorReading [0x00] New-Object byte[]' -NetFn 0x04 -Cmd 0x2D -Data ([byte[]]::new(1))

    Log ""
    Log "--- C. same command, explicit sized buffer ---"
    $buf = New-Object 'byte[]' 32
    $buf[0] = 0x00
    Try-Call -Name 'GetSensorReading 32-byte buffer size=1' -NetFn 0x04 -Cmd 0x2D -Data $buf
    $buf6 = New-Object 'byte[]' 32
    $buf6[4] = 0x00; $buf6[5] = 0xFF
    Try-Call -Name 'GetSDR 32-byte buffer size=6' -NetFn 0x0A -Cmd 0x21 -Data $buf6

    Log ""
    Log "--- D. Get SDR, 6-byte payload variants ---"
    Try-Call -Name 'GetSDR 6 bytes (cast)' -NetFn 0x0A -Cmd 0x21 -Data ([byte[]]@(0, 0, 0, 0, 0x00, 0xFF))
    Try-Call -Name 'GetSDR 7 bytes (leading 0x00)' -NetFn 0x0A -Cmd 0x21 -Data ([byte[]]@(0x00, 0, 0, 0, 0, 0x00, 0xFF))

    Log ""
    Log "--- E. legacy WMI API (Get-WmiObject .InvokeMethod) ---"
    try {
        $w = Get-WmiObject -Namespace root\wmi -Class Microsoft_IPMI -ErrorAction Stop
        $res = $w.InvokeMethod('RequestResponse', @(
            [byte]0x04, [byte]0x2D, [byte]0x00, [byte]0x20,
            [byte[]]@(0x00), [uint32]1
        ))
        Log ("  legacy InvokeMethod GetSensorReading          returnvalue=0x{0:X}" -f $res)
    }
    catch {
        Log ("  legacy InvokeMethod                           EXCEPTION: " + $_.Exception.Message)
    }

    Log ""
    Log "--- F. RequestResponseEx ---"
    try {
        $inst = Get-Inst
        $r = Invoke-CimMethod -InputObject $inst -MethodName RequestResponseEx -Arguments @{
            NetworkFunction = [byte]0x04
            Command         = [byte]0x2D
            Lun             = [byte]0
            ResponderAddress = [byte]0x20
            Data            = [byte[]]@(0x00)
            DataSize        = [uint32]1
            RequestDataSize = [uint32]1
        } -ErrorAction Stop
        Log ("  RequestResponseEx GetSensorReading [0x00]     CC=0x{0:X2} size={1} data=[{2}]" -f $r.CompletionCode, $r.ResponseDataSize, (Hex $r.ResponseData))
    }
    catch {
        Log ("  RequestResponseEx                             EXCEPTION: " + $_.Exception.Message)
    }

    Log ""
    Log "=== done ==="
}
catch {
    Log ("FATAL: " + $_.Exception.Message)
}
