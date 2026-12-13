# FanControl.Ipmi — transport and protocol

## Purpose

The only place that knows how to talk to this board's BMC. Contains the
in-band IPMI transport, the OEM duty driver, sensor reading through the CIM provider,
and reading of the BMC system event log (SEL).

## Ownership

Owns the request format, completion codes, unit conversion, and all empirical
quirks of the firmware. Does not own the regulation policy — it is in `Core`.

## Local Contracts

All items are verified on the live board (BMC 6.02) and are not assumptions.

- Transport: `root\wmi:Microsoft_IPMI`, method `RequestResponse`.
  **`ResponseData[0]` is the completion code**, data starts at index 1.
- The WMI class instance is created once and reused; access is serialized by
  a lock, because KCS is the only channel.
- OEM control command: NetFn `0x2E`, Cmd `0x44`, payload **exactly 6 bytes**:
  `FD 19 00 <channel> 01 <duty>`. The first three bytes are the manufacturer ID `0x0019FD`
  in little-endian. Any other length → `0xC7`.
- Duty `0xFF` ("auto") is rejected with `0xCC`. **Returning control to the firmware does not exist.**
- `Get SDR` is `0x0A/0x23`; the standard `0x21` on this firmware answers `0xC7`.
  Do not "fix" it to `0x21`.
- System event log (SEL), NetFn `0x0A`: `Get SEL Info` `0x40`,
  `Get SEL Allocation Info` `0x41`, `Reserve SEL` `0x42`, `Get SEL Entry` `0x43`,
  `Get SEL Time` `0x48`. Read-only commands; `Clear`/`Delete`/`Add`/`Set SEL Time`
  are not used in the project.
- `Get SEL Entry`: request **exactly 6 bytes** — reservation(2)=`0000h` + record ID(2) + offset(1)
  + byte count(1); lengths 5/7/8/9 → `0xC7`. Count `0x00` returns an empty record
  (only the next ID comes), `0xFF` — the whole 16-byte record. Reservation is not needed for
  offset 0 and is required for nonzero (without it `0xC5`). ID `0000h` is the first record,
  `FFFFh` is the last; the "next record ID" in the response equals `FFFFh` when the log is exhausted.
- SEL record (16 bytes, 1-indexed): 1–2 record ID, 3 record type (0x02 — system),
  4–7 timestamp (32-bit seconds), 8 generator (0x20 — BMC address), 9 reserved
  (0x00), 10 event message format version (0x04 — IPMI v2.0), 11 sensor type,
  12 sensor number, 13 event direction/type, 14–16 event data. The constant `0x04`
  at byte 10 is **the format version, not the sensor type**; the "type/number/data" boundaries were cross-checked
  against the board's SDR dump and the AIDA64 report's event data column.
- The BMC clock **stores the host's local wall-clock time as a UTC epoch**: the raw seconds
  are formatted as UTC without arithmetic correction; adding the offset shifts all
  labels. Records earlier than 2000-03-01 are from the era of unset BMC clocks (time unreliable).
- Event-only sensors of this board (numbers 0xD0–0xDF per the SDR dump): SEL_Status (0xD1),
  ACPI_Power_State (0xD3), Button_Status (0xD4), Pwr_Unit_Status (0xD8) and others — names
  and descriptions in `SelEventDecoder`; analog sensors are labeled by type and number.
- Decoding was cross-checked line-by-line against the AIDA64 report (measured 2026-12-07, record ranges
  0x0044–0x005C, 0x017F–0x019C, 0x03F5–0x03FA): threshold events (class 01h, offset —
  bits 3:0 of data byte 1, DMTF DSP0244 table 33: 09h — upper critical, rising)
  match AIDA's "Hi Crit Thresh" / "HiC Thresh OK now"; buttons (00h — power,
  02h — reset); ACPI (00h — S0/G0, 05h — S4/S5 soft-off, AIDA's "S5/G2"); Power Unit
  (04h — AC restoration, removal). Event class — bits 6:0 of the direction/type
  byte (01h threshold, 6Fh sensor-specific, 70h–7Fh OEM).
- Record source: generator 0x20 is BMC (cross-checked with Get Device ID); other generators
  are shown in hexadecimal form ("0041" — system software events).
- Sensor types 1Fh — OS Boot (offsets 00–03: boot completed A:/C:/PXE/diagnostic,
  DMTF DSP0244 §5.17) and 20h — OS Critical Stop (sequence Table 42-3 1D–22).
- Decoding limitations (documented): satellite OEM records of generator 0x37
  (AIDA's "OEM Event 37 01", displayed as a continuation line with 6 data bytes) have
  OEM layout outside the standard 16-byte record — shown as raw bytes;
  extended OEM data of such records is not decoded.
- Sensor labels and thresholds: the decoder accepts an optional CIM reading snapshot
  (`SensorReading` — Core): the analog sensor name is taken from the snapshot with the same cleanup
  as in the web layer (drop "(x.y.z)", drop the "_Value" suffix, underscores to
  spaces — the rule is intentionally duplicated: the layers do not depend on each other); threshold
  values are `CriticalHigh`/`CriticalLow` for offsets 08h/09h and 02h/03h; for other
  thresholds the value is absent from the snapshot — text without a value. Threshold phrasing:
  "upper critical threshold (50 °C) — triggered/cleared". If the sensor is not in the snapshot — the fallback
  form "type 0xNN number".
- One KCS call on this board takes ~75 ms (WMI + IPMIDrv + KCS): reading a log of
  ~2000 records takes minutes. Reading is chunked and must not block the regulation loop:
  the transport lock is taken per call, the loop "breathes" between records.
- Sensors: `root\hardware:CIM_NumericSensor`, `value = CurrentReading * 10^UnitModifier`;
  thresholds arrive in the same raw units and are scaled by the same multiplier.
- Unit codes: `2` = °C, `19` = RPM, `5` = V, `7` = W.
- RPM: `RPM = ticks * 138`. The sensor number is taken from `DeviceID` (first component,
  decimal): `0x60` = `CPU_FAN`, `0x61` = `SYS_FAN_1`.
- An elevated token or `LocalSystem` is required: without it the CIM provider is empty and `0xCA2` is unavailable.

## Work Guidance

- A new BMC write path is added only after verifying the corresponding read
  and with a run on channel `0xFF` to confirm the format.
- Keep magic bytes and completion codes as named constants, not literals
  in command code.
- Do not throw on a nonzero completion code: a BMC rejection is data
  that the calling code triggers (the channel may be uncontrolled).
- The CIM provider is polled in full (51 sensors); partial WQL queries are unnecessary
  and slower due to overhead.

## Verification

```powershell
# administrator required
src\FanControl.Cli\bin\Release\net10.0-windows\FanControl.Cli.exe devid
src\FanControl.Cli\bin\Release\net10.0-windows\FanControl.Cli.exe sensors fan
tools\verify-cli.ps1
```

## Child DOX Index

No child documents.