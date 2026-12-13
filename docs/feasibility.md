# Tyan S8030 — technical feasibility check

Date: 2026-12-03. Verified on the live system, all measurements are recorded facts, not estimates.

## Short answer

**Feasible.** Both reading sensors and controlling RPM work from the host under Windows,
without network access to the BMC and without firmware modification.

- Sensors: **51** sensors with names, units, and values in engineering quantities — readable.
- Control: the IPMI OEM command is accepted and **really changes RPM** (verified: `CPU_FAN` 2208 → 828 RPM).

## System configuration

| | |
|---|---|
| Board | TYAN S8030GM2NE (`5411T6180007`) |
| BIOS | AMI V4.04, 26.02.2025 |
| BMC | IPMI 2.0, Device ID `0x20`, firmware **6.02** |
| BMC, interface | **KCS**, I/O port **`0xCA2`**, interrupt-free polling (SMBIOS Type 38) |
| CPU | AMD EPYC 7K62, 48C/96T |
| GPU | RTX 5060 Ti + RTX 3060 |
| OS | Windows 10 Pro 19045 |

## Access channels: what is eliminated

**The P2A bridge (p2afan approach) — not applicable.** There is not a single ASPEED PCI device in the
system (`VEN_1A03` is absent; onboard video is disabled in BIOS). Besides, p2afan is Linux-only.

**IPMI over LAN — unavailable** (the BMC is not visible on the network).

## What works: in-band IPMI through the Windows driver

`IPMIDrv.sys` is already bound to `ACPI\IPI0001`, WMI class `root\wmi:Microsoft_IPMI`,
method `RequestResponse`. Requires administrator rights (access to the I/O port).
Works as is, without third-party drivers and without installing ipmitool.

Empirically discovered quirks:

- **`ResponseData[0]` is the completion code**, data starts at index 1.
- `Get SDR` on this firmware lives at command **`0x0A/0x23`**, not the standard `0x0A/0x21`
  (the latter answers `0xC7`). Response format: `CC, nextRecordId(2), recordId(2), version, type, len, data`.
- Total SDR records: **79**.

## Reading sensors

The main path is the IPMI CIM provider: `root\hardware`, class `CIM_NumericSensor`.
It returns `ElementName`, `CurrentReading`, `UnitModifier`, `BaseUnits`, thresholds. Values are live.

Conversion: `value = CurrentReading * 10^UnitModifier`.

Verified units: `2` = °C, `19` = RPM, `5` = V, `7` = W.

| Sensor | Value | Unit |
|---|---|---|
| `CPU_Tctl_Value` | 45–46 | °C |
| `MB_Air_Inlet` | 44–45 | °C |
| `SYS_Air_Outlet` | 41–43 | °C |
| `CPU_MOSFET` / `CPU_SOC_MOSFET` | 45 | °C |
| `DIMM_MOSFET_1` / `_2` | 46 / 54 | °C |
| `P0_UMC0..7` | 44–56 | °C |
| `CPU_FAN` | 2208 | RPM |
| `SYS_FAN_1` | 1794 | RPM |
| `SYS_FAN_2…12` | 0 (no fans) | RPM |
| `VDD_5_DUAL` / `VDD_12_RUN` / `VBAT_3V3` | 5.01 / 12.03 / 3.10 | V |
| `PSU0/1_*`, `M.2/M.3_NVMe_*`, `X550_TEMP` | 0 (no hardware) | — |

The fallback path for fast polling — raw `Get Sensor Reading` (`0x04/0x2D`) by sensor number:
`CPU_FAN` = `0x60`, `SYS_FAN_1` = `0x61`, … For fans **RPM = ticks × 138**
(16 ticks = 2208 RPM, 13 = 1794 RPM, 6 = 828 RPM).

GPU temperatures — through NVML (`nvidia-smi`), the BMC does not see them.

## RPM control

Tyan OEM command: NetFn **`0x2E`**, Command **`0x44`**, payload **exactly 6 bytes**:

```
FD 19 00 <channel> 01 <duty>        duty = 0..100 (decimal)
```

Channels: `0` = CPU_FAN, `1..5` = presumed CPU1/SYS_FAN_1..4.

Format check (channel `0xFF` — deliberately nonexistent, no fan touched):

| Payload | Response |
|---|---|
| `FD 19 00 FF` (4 B) | `0xC7` — wrong length |
| `FD 19 00 FF 01` (5 B) | `0xC7` |
| `FD 19 00 FF 01 64` (6 B) | **`0xCC`** — parameter out of range ⇒ format and length are correct |
| `FD 19 00 FF 01 64 00` (7 B) | `0xC7` |

Live test on a real channel: `0x2E/0x44 FD 19 00 00 01 19` (channel 0, 25 %)
→ `CC=0x00`, `CPU_FAN` **2208 → 828 RPM**, then returning to 100 % restores RPM.

### Channel map

| Channel | Result |
|---|---|
| 0 | **CPU_FAN** — confirmed (2208 → 828 RPM) |
| 1, 2, 3, 4, 5 | no fan reaction found |

This is an open question: `SYS_FAN_1` (1794 RPM) did not react to any channel of 1..5.
Possible causes: the fan on this header is 3-pin (PWM does not control it),
or on this firmware the chassis channels require enabling manual mode separately.
Needs clarification during development — this is the only unresolved item.

## Constraints affecting the architecture

1. **"Auto" mode is not supported.** `duty = 0xFF` is rejected (`0xCC`), i.e. control cannot be returned
   to the BMC firmware through IPMI. Consequence: the application must *always* hold the setpoint itself,
   and on stop — set a safe 100 %, not "hand it back".
2. **Telemetry delay of 2–6 s.** A sharp setpoint change is not immediately visible in RPM, so the
   regulator must limit the rate of change (slew rate), otherwise there will be oscillation.
3. **Administrator is required.** Access to `0xCA2` and the CIM provider exists only for an elevated process
   and a service running as `LocalSystem`. A GUI process with ordinary rights will not see the sensors.
4. **The BMC does not overwrite the setpoint.** Frequent rewriting (like `hold_interval` in p2afan) is not needed:
   the written setpoint holds.

## Proposed architecture

```
Windows service (LocalSystem)        →  tray icon (minimal control)
  ├─ sensor polling: CIM + NVML      →  web interface in the browser
  ├─ regulator: thresholds, bands      (monitoring, settings, charts)
  ├─ PWM writes: OEM 0x2E/0x44
  └─ failsafe on sensor loss
```

Why a service: control must work around the clock without an open elevated window,
and the tray and web interface — talk to the service through local IPC/HTTP.

Useful ideas from p2afan worth porting (not code, but the approach): independent zones,
"the hottest source wins", `min_duty`, instant rise / smooth descent,
failsafe on critical temperature and sensor loss, fan stall detection.

## Verification tools

Everything in `tools/`, each script requires running as administrator and writes a log next to itself.

| File | Purpose |
|---|---|
| `probe-ipmi.ps1` | KCS channel, `Get Device ID`, SDR walk |
| `probe2-ipmi.ps1` | WMI marshalling diagnostics |
| `probe3-ipmi.ps1` | SDR reservation, sensor scanning, OEM probes |
| `probe4-ipmi.ps1` | OEM command length enumeration on the safe channel `0xFF` |
| `test-actuation.ps1` | the first PWM write test |
| `test2-map.ps1` | BMC setpoint-overwrite hypothesis |
| `test3-live.ps1` | SDR dump + live readings under load |
| `test4-map.ps1` | "channel → fan" map |
| `sdr-dump.txt` | full dump of 80 SDR records |

## Conclusion

There are no technical blockers. The core of the application — a service that reads temperatures
(CIM + NVML), computes the setpoint from thresholds and bands, and writes it with the IPMI OEM command — is feasible
on .NET without third-party drivers and without BIOS/BMC changes.

Before implementation, one question must be closed: which channels control the chassis
fans (`SYS_FAN_1`, 1794 RPM) and are they PWM-controllable at all.