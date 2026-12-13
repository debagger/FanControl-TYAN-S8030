# Read-only SEL probe v4: correct 6-byte Get SEL Entry layout per spec:
#   reservation(2) + recordId(2) + offset(1) + bytesToRead(1); 0xFF = whole record.
# Previous probes sent bytesToRead=0, which is why no record data came back.
# Read-only commands only (Info/Reserve/Entry/Time).
$ErrorActionPreference = 'Continue'
$outPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'publish\sel-probe-output.txt'
Set-Content -Path $outPath -Value ("=== SEL probe v4 {0:yyyy-MM-dd HH:mm:ss} ===" -f (Get-Date)) -Encoding UTF8
function W([string]$s) { Add-Content -Path $outPath -Value $s -Encoding UTF8 }
function Hex($bytes) {
    if ($null -eq $bytes -or $bytes.Count -eq 0) { return '' }
    $parts = @()
    foreach ($b in $bytes) { $parts += ('{0:X2}' -f [int]$b) }
    return ($parts -join ' ')
}

try {
    $searcher = New-Object System.Management.ManagementObjectSearcher('root\wmi', 'SELECT * FROM Microsoft_IPMI')
    $ipmi = $null
    foreach ($c in $searcher.Get()) { $ipmi = $c; break }
    if ($null -eq $ipmi) { W 'FATAL: Microsoft_IPMI not found'; exit 1 }
} catch {
    W ('FATAL: WMI open failed: ' + $_.Exception.Message)
    exit 1
}

function Send-Ipmi([byte]$netFn, [byte]$cmd, [byte[]]$data) {
    try {
        $inParams = $ipmi.GetMethodParameters('RequestResponse')
        $inParams['NetworkFunction'] = $netFn
        $inParams['Command'] = $cmd
        $inParams['Lun'] = [byte]0
        $inParams['ResponderAddress'] = [byte]0x20
        $inParams['RequestData'] = $data
        $inParams['RequestDataSize'] = [uint32]$data.Length
        $outParams = $ipmi.InvokeMethod('RequestResponse', $inParams, $null)
        $raw = $outParams['ResponseData']
        $cc = [byte]0xFF
        if ($null -ne $raw -and $raw.Count -ge 1) { $cc = [byte]$raw[0] }
        return @{ cc = $cc; raw = $raw }
    } catch {
        return @{ cc = [byte]0xFE; raw = $null; err = $_.Exception.Message }
    }
}

function Payload($raw) {
    if ($null -eq $raw -or $raw.Count -lt 2) { return @() }
    $p = @()
    for ($i = 1; $i -lt $raw.Count; $i++) { $p += [byte]$raw[$i] }
    return $p
}

# reservation(2)=0000 + recordId(2) + offset(1) + bytesToRead(1)
function Read-Record([int]$recId, [int]$offset, [int]$count) {
    $req = @(
        [byte]0, [byte]0,
        [byte]($recId -band 0xFF), [byte](($recId -shr 8) -band 0xFF),
        [byte]($offset -band 0xFF), [byte]($count -band 0xFF)
    )
    return Send-Ipmi 0x0A 0x43 ([byte[]]$req)
}

function SensorTypeName([int]$t) {
    switch ($t) {
        0x01 { 'Temperature' } 0x02 { 'Voltage' } 0x03 { 'Current' } 0x04 { 'Fan' }
        0x08 { 'Power Supply' } 0x09 { 'Power Unit' } 0x0C { 'Memory' }
        0x10 { 'Event Logging Disabled' } 0x12 { 'System Event' } 0x13 { 'Critical Interrupt' }
        0x14 { 'Button/Switch' } 0x22 { 'System ACPI Power State' }
        default { ('type 0x{0:X2}' -f $t) }
    }
}

function Log-Record([string]$tag, $r) {
    $pl = Payload $r.raw
    if ($pl.Count -lt 18) { W ("  {0}: short payload ({1} bytes) cc=0x{2:X2}" -f $tag, $pl.Count, $r.cc); return 0 }
    $nextId = [int]$pl[0] -bor ([int]$pl[1] -shl 8)
    $rec = @()
    for ($i = 2; $i -lt 18; $i++) { $rec += [byte]$pl[$i] }
    $rid = [int]$rec[0] -bor ([int]$rec[1] -shl 8)
    $rtype = [int]$rec[2]
    $ts = [uint32]([int]$rec[3] -bor ([int]$rec[4] -shl 8) -bor ([int]$rec[5] -shl 16) -bor ([int]$rec[6] -shl 24))
    $genId = [int]$rec[7]
    $reserved = [int]$rec[8]
    $evmRev = [int]$rec[9]
    $sensorType = [int]$rec[10]
    $sensorNum = [int]$rec[11]
    $dirType = [int]$rec[12]
    $d1 = [int]$rec[13]; $d2 = [int]$rec[14]; $d3 = [int]$rec[15]
    $tsText = 'zero'
    if ($ts -gt 0) {
        # The BMC clock stores local time as UTC: format as UTC -
        # this gives the "wall-clock" local reading without any offset.
        $tsText = [DateTimeOffset]::FromUnixTimeSeconds($ts).ToString('yyyy-MM-dd HH:mm:ss')
    }
    W ("  {0}: next=0x{1:X4} rid=0x{2:X4} type=0x{3:X2} ts={4} ({5}) gen=0x{6:X2} rsv=0x{7:X2} evm=0x{8:X2} sensor={9} (0x{10:X2} num 0x{11:X2}) dir=0x{12:X2} data={13:X2} {14:X2} {15:X2}" -f `
        $tag, $nextId, $rid, $rtype, $ts, $tsText, $genId, $reserved, $evmRev, (SensorTypeName $sensorType), $sensorType, $sensorNum, $dirType, $d1, $d2, $d3)
    W ("     raw=[{0}]" -f (Hex $rec))
    return $nextId
}

# --- first record, whole record ---
$r = Read-Record 0 0 0xFF
$pl = Payload $r.raw
W ('read rec=0000 offset=0 count=FF: cc=0x{0:X2} payloadBytes={1} payload=[{2}]' -f $r.cc, $pl.Count, (Hex $pl))
if ($r.cc -eq 0 -and $pl.Count -ge 18) { Log-Record 'FIRST' $r | Out-Null }

# --- last record via FFFFh ---
$r = Read-Record 0xFFFF 0 0xFF
$pl = Payload $r.raw
W ('read rec=FFFF offset=0 count=FF: cc=0x{0:X2} payloadBytes={1} payload=[{2}]' -f $r.cc, $pl.Count, (Hex $pl))
if ($r.cc -eq 0 -and $pl.Count -ge 18) { Log-Record 'LAST' $r | Out-Null }

# --- partial read check: two halves of record 1 ---
$r = Read-Record 1 0 8
W ('partial rec=1 offset=0 count=8: cc=0x{0:X2} payload=[{1}]' -f $r.cc, (Hex (Payload $r.raw)))
$r = Read-Record 1 8 8
W ('partial rec=1 offset=8 count=8: cc=0x{0:X2} payload=[{1}]' -f $r.cc, (Hex (Payload $r.raw)))

# --- chain walk with full records, bounded ---
$cur = 0
$logged = 0
$guard = 0
while ($cur -ne 0xFFFF -and $logged -lt 25 -and $guard -lt 80) {
    $guard++
    $r = Read-Record $cur 0 0xFF
    if ($r.cc -ne 0) { W ('  chain stopped at 0x{0:X4}: cc=0x{1:X2}' -f $cur, $r.cc); break }
    $pl = Payload $r.raw
    if ($pl.Count -lt 18) { W '  chain stopped: short payload'; break }
    $next = Log-Record ('CHAIN-{0:D3}' -f $logged) $r
    if ($null -eq $next -or $next -eq 0) { break }
    $cur = $next
    $logged++
}

W '=== done ==='