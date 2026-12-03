#requires -RunAsAdministrator
<#
  Actuation test - Tyan S8030GM2NE.

  Context: the BMC currently holds the fans at (near) full speed, so the ONLY
  safe direction to probe is downward, and the guaranteed rollback is an
  explicit 100% write - which is exactly the state we started in.

  Sequence:
    1. baseline snapshot (RPM + temperatures)
    2. channel 2 -> 40%   : proves the OEM write actually reduces fan speed
    3. channel 2 -> 100%  : prove rollback works (back to the original state)
    4. channel 2 -> 0xFF  : probe whether the BMC accepts "auto" on this fw
#>

$script:logPath = Join-Path $PSScriptRoot 'actuation.log'
"=== actuation $(Get-Date -Format o) ===" | Set-Content -Path $script:logPath -Encoding UTF8

function Log([string]$m) { $m | Tee-Object -FilePath $script:logPath -Append | Out-Host }
function Hex($b) { if (-not $b) { return '' }; (($b | ForEach-Object { '{0:X2}' -f $_ }) -join ' ') }

$script:inst = $null
function Call {
    param([string]$Name, [byte]$NetFn, [byte]$Cmd, [byte[]]$Data = @())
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
        Log ("  {0,-34} CC=0x{1:X2} [{2}]" -f $Name, $r.CompletionCode, (Hex $r.ResponseData))
        return $r
    }
    catch { Log ("  {0,-34} EXCEPTION: {1}" -f $Name, $_.Exception.Message); return $null }
}

function Sensor([string]$like) {
    Get-CimInstance -Namespace root\hardware -ClassName CIM_NumericSensor -ErrorAction SilentlyContinue |
        Where-Object { $_.ElementName -like $like } | Select-Object -First 1
}
function Value([string]$like) {
    $s = Sensor $like
    if (-not $s -or $null -eq $s.CurrentReading) { return $null }
    return [math]::Round(([double]$s.CurrentReading * [math]::Pow(10, [int]$s.UnitModifier)), 0)
}
function Set-Duty([int]$pwm, [int]$duty) {
    return Call -Name ("SET pwm=$pwm duty=$duty") -NetFn 0x2E -Cmd 0x44 `
        -Data ([byte[]]@(0xFD, 0x19, 0x00, [byte]$pwm, 0x01, [byte]$duty))
}
function Snapshot([string]$tag) {
    $cpu = Value 'CPU_FAN*'
    $s1 = Value 'SYS_FAN_1*'
    $tctl = [double](Value 'CPU_Tctl*')
    $out = Value 'SYS_Air_Outlet*'
    $inl = Value 'MB_Air_Inlet*'
    Log ("  [{0,-14}] CPU_FAN={1,6}  SYS_FAN_1={2,6} RPM | Tctl={3} C  outlet={4} C  inlet={5} C" -f $tag, $cpu, $s1, ($tctl/10), $out, $inl)
    return @{ Cpu = $cpu; S1 = $s1 }
}

try {
    Log "--- baseline (should be near full speed) ---"
    $base = Snapshot 'baseline'

    Log ""
    Log "--- step 1: channel 2 -> 40% (expect slower, quieter) ---"
    [void](Set-Duty 2 40)
    Start-Sleep -Seconds 14
    $low = Snapshot 'after 40%'

    $dropped = ($null -ne $low.S1 -and $null -ne $base.S1 -and $low.S1 -lt $base.S1) -or
               ($null -ne $low.Cpu -and $null -ne $base.Cpu -and $low.Cpu -lt $base.Cpu)
    Log ("  verdict: fan speed " + $(if ($dropped) { 'DROPPED -> OEM control works' } else { 'did not drop' }))

    Log ""
    Log "--- step 2: rollback -> 100% ---"
    [void](Set-Duty 2 100)
    Start-Sleep -Seconds 12
    $restored = Snapshot 'after 100%'
    $ok = ($null -ne $restored.S1 -and $null -ne $base.S1 -and $restored.S1 -ge ($base.S1 * 0.95))
    Log ("  rollback to baseline speed: " + $ok)

    Log ""
    Log "--- step 3: probe AUTO (duty 0xFF) ---"
    $auto = Set-Duty 2 0xFF
    Log ("  auto restore accepted by BMC: " + ($auto -and $auto.CompletionCode -eq 0))
    Start-Sleep -Seconds 8
    [void](Snapshot 'after auto')

    Log ""
    Log "  NOTE: current state is full speed either way - no thermal risk left behind."
    Log ""
    Log "=== done ==="
}
catch { Log ("FATAL: " + $_.Exception.Message); Log ($_.ScriptStackTrace) }
