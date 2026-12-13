# FanControl — TYAN S8030 fan control from Windows

## Purpose

A host application for sensor monitoring and adaptive fan control
on the TYAN S8030GM2NE board under Windows. The task is to replace the BMC firmware's
all-or-nothing cooling with threshold-based regulation, so the machine stays cold without constant
100 % noise.

There is no network access to the BMC: the only channel is in-band IPMI through the Windows
driver (KCS at I/O `0xCA2`, `IPMIDrv.sys`).

## Ownership

The root document owns: project purpose, platform constraints,
DOX rules, global user preferences, and the index of child documents.
Domain details live in the child `AGENTS.md` files.

## Local Contracts

### Verified hardware facts

Measured on the live system 2026-12-03, details in `docs/feasibility.md`.

- Board TYAN S8030GM2NE, BIOS AMI V4.04, BMC **6.02**, IPMI 2.0, KCS I/O `0xCA2`.
- There is **no ASPEED PCI device** in the system (`VEN_1A03`): the p2afan approach (P2A bridge) does not apply.
- IPMI: WMI `root\wmi:Microsoft_IPMI`, method `RequestResponse`.
  **`ResponseData[0]` is the completion code**, the payload starts at index 1.
- Fan control: NetFn `0x2E`, Cmd `0x44`, payload **exactly 6 bytes**:
  `FD 19 00 <channel> 01 <duty 0..100>`.
- **There is no "auto" mode**: duty `0xFF` is rejected (`0xCC`). The firmware never
  returns the fans to itself — "stop control" means "set a safe setpoint".
- `Get SDR` on this firmware is command `0x0A/0x23`; the standard `0x21` answers `0xC7`.
- Sensors: `root\hardware:CIM_NumericSensor`, `value = CurrentReading * 10^UnitModifier`.
  Unit codes: `2` = °C, `19` = RPM, `5` = V, `7` = W.
- Fan RPM: `RPM = ticks * 138`.
- Channel `0` = `CPU_FAN` — confirmed (2208 → 828 RPM at 25 %).
  Channels `1..5` showed no RPM reaction; `SYS_FAN_1` is a 3-pin fan, PWM does not control it.
- RPM telemetry lags a setpoint change by **2–6 s**.
- `0xCA2` and the CIM provider are available only to an elevated process or a service running as `LocalSystem`.

### Safety rules

- Any new script or tool is first verified **read-only**; setpoint writes happen
  only after the initial state is known.
- Probe writes of the OEM command are performed with a deliberately nonexistent channel `0xFF`,
  to check the format without touching any fan.
- Tests that change RPM must return the setpoint to its initial state in `finally`.
- On sensor loss or service stop — setpoint 100 %, never "leave it as it was".

## Work Guidance

- Code, identifiers, documentation and all user-facing messages are English. The web interface is bilingual (English with a Russian option): the language switcher persists the choice, English is the fallback, and both dictionaries live in `web/src/lib/i18n.ts`.
- Target runtime — **.NET 10 LTS**. Do not use other versions.
- Publishing — **self-contained `win-x64`**: the application must not require an installed .NET.
- `PublishTrimmed` is forbidden: it breaks `System.Management` (WMI/COM) and minimal ASP.NET Core APIs.
- The web interface — **Vue 3 + TypeScript + Vite**; the build is written to `src/FanControl.Service/wwwroot`.
  Node is a dependency of the development stage only.
- The distributable folder is built by `.\build.ps1`: the UI first, then both exes into one directory.
  Both exes must sit side by side — the tray looks for the service next to itself, and only then
  "Install service" becomes active in its menu.
- PowerShell scripts containing Cyrillic are saved as UTF-8 **with BOM**: Windows PowerShell 5.1 without a BOM
  reads the file as ANSI, the Cyrillic turns into garbage and script parsing fails.
- Before editing, read the DOX chain from the root to the target path. After significant
  changes, update the affected `AGENTS.md` files.

## Verification

```powershell
dotnet build -c Release            # the whole solution, 0 errors expected
dotnet build -c Release -warnaserror
dotnet test -c Release             # all solution tests (Core + Service)
cd web; npm run typecheck; npm run build
dotnet publish src/FanControl.Service -c Release -r win-x64 --self-contained true
```

Verification on the live machine (requires administrator):

```powershell
FanControl.Cli devid                # BMC answers, firmware and IPMI version
FanControl.Cli sensors fan          # RPM values are read
tools\verify-cli.ps1                # smoke test of the new code against the real BMC
tools\verify-publish.ps1            # self-contained publish + run + API/UI check
tools\verify-package.ps1            # check of the built publish\app folder
.\build.ps1                         # build the entire distributable folder
```

## Child DOX Index

- [`src/AGENTS.md`](src/AGENTS.md) — solution composition, project rules, build conventions.
- [`web/AGENTS.md`](web/AGENTS.md) — Vue frontend: structure, API contract, build into wwwroot.
- [`docs/AGENTS.md`](docs/AGENTS.md) — long-lived documents, including the feasibility report.
- [`tools/AGENTS.md`](tools/AGENTS.md) — PowerShell verification tools and hardware work rules.