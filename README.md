# FanControl for TYAN S8030

A Windows host application for the **TYAN S8030GM2NE** server board that replaces the BMC
firmware's all-or-nothing cooling with adaptive per-fan regulation. It reads all BMC sensors
in-band through the Windows IPMI driver (KCS, `IPMIDrv.sys`) — no network access to the BMC is
needed — and sets PWM duty through the board's OEM IPMI command, so the machine stays cold
without constant 100 % fan noise.

![Dashboard](docs/screenshot.png)

## Features

- **51 BMC sensors** — temperatures, fan RPM, voltages, power — polled in-band via IPMI
  (`root\wmi:Microsoft_IPMI` and `root\hardware:CIM_NumericSensor`), once per regulation tick.
- **Adaptive regulation loops**: several fans regulated independently; each loop can follow
  multiple temperature sources with its own threshold and hysteresis band, ramp rates,
  minimum duty and a critical temperature. Duty is recalculated every tick and written to the
  BMC with slew limiting.
- **Failsafe by design**: if a source sensor is lost or the service stops regulating, the duty
  goes to 100 % — the firmware never returns the fans to itself, so "stop control" means
  "set a safe setpoint".
- **Channel probe**: the board cannot report what is plugged into a header, so the app changes
  duty and watches the tachometer. Channels with a 3-pin fan or an empty header are marked
  "no fan" / "not controllable" and their controls are blocked — the UI never pretends to
  control something that does not respond to PWM.
- **Manual mode** per channel with a duty slider; the value is persisted in settings, so a page
  reload does not desync slider and fan.
- **Web interface** (served by the service on `127.0.0.1:5080`):
  - dashboard with pinned KPI tiles, a 24 h temperature history chart with zoom, pan and a
    follow window, regulation loop cards with per-sensor temperature scales, and a
    "hottest sensors" panel;
  - details screen with all sensors grouped by kind and star-selection of dashboard pins;
  - BMC system event log (SEL) viewer decoded into human-readable labels;
  - **bilingual UI**: English with a Russian option, switcher in the top bar, choice persisted.
- **Windows service + tray app**: the service runs as `LocalSystem` (required for I/O `0xCA2`
  and the CIM provider), the tray offers install/start/stop and a live tooltip.
- **Self-contained distribution**: one folder, no .NET, Node or VC++ Redistributable on the
  target machine.

## How it works

| Layer | Mechanism |
|---|---|
| Sensors | WMI `Microsoft_IPMI.RequestResponse` (in-band IPMI over KCS at I/O `0xCA2`); `Get SDR` via the board-specific command pair `0x0A/0x23` |
| Fan control | OEM command NetFn `0x2E`, Cmd `0x44`, 6-byte payload `FD 19 00 <channel> 01 <duty>` |
| Regulation | per-loop PID-like curve: target duty from thresholds and bands, ramp-limited, written every tick |
| History | ring buffer on the service, 24 h depth, aggregated at the loop period; charted by the UI from `/api/history` |
| UI | static Vue 3 bundle in `wwwroot`, served by the service; REST API under `/api/*` |

The firmware has **no "auto" mode**: the command that would return control is rejected, and a
duty set by the app persists until something else writes it (including a reboot of the board,
not just the BMC). This is why the failsafe exists.

## Requirements

| | |
|---|---|
| OS | Windows 10 / 11, x64 |
| Board | TYAN S8030GM2NE (verified with BIOS V4.04, BMC 6.02, IPMI 2.0) |
| Runtime | nothing to install — the package is self-contained |
| Rights | administrator — only for installing and starting the service |

## Download

Every release carries a `FanControl-<version>-win-x64.zip`: `app\` (the self-contained
distribution) and `install-service.ps1` beside it. Unzip anywhere on a local disk and run
`install-service.ps1` in PowerShell as administrator — the service is installed to
`C:\Program Files\FanControl`, autostart is registered and the tray is added to startup.
Re-running the script on a newer archive updates the installation in place; settings and
logs live in `%ProgramData%\FanControl` and survive both install and update.

Releases: <https://github.com/debagger/FanControl-TYAN-S8030/releases>

## Installation

The distributable is one folder with `FanControl.Tray.exe`, `FanControl.Service.exe` and
`wwwroot\`. Both exes must stay side by side: the tray finds the service next to itself.

Automatically, from the build folder, in PowerShell as administrator:

```powershell
tools\install-service.ps1
```

The script copies the package to `C:\Program Files\FanControl`, registers `FanControlService`
with autostart and restart-on-failure, starts it and adds the tray to startup. Settings and
logs live in `%ProgramData%\FanControl` and survive reinstallation.

Manually: copy the folder to a local disk, run `FanControl.Tray.exe`, then tray menu →
**"Install service…"** → **"Start service"** → **"Open interface"**. Full guide with
troubleshooting: [docs/installation.md](docs/installation.md).

## Building from source

Requirements: .NET 10 SDK, Node.js LTS.

```powershell
.\build.ps1                  # full build into publish\app (UI + both exes + README)
.\build.ps1 -SkipFrontend    # reuse the already built UI
```

Development loop (hot UI reload against a running service):

```powershell
cd web
npm install
npm run dev                  # vite on 127.0.0.1:5173, proxies /api to the service on 5080
```

Checks:

```powershell
dotnet build -c Release
dotnet test -c Release
cd web; npm run typecheck; npm run build
```

## Project layout

```
src/FanControl.Core       regulation math: thresholds, slew limiting, failsafe (tested)
src/FanControl.Ipmi       in-band IPMI transport, SDR/sensor reading, OEM fan command, SEL decoding
src/FanControl.Service    Windows service: polling, regulation loop, history store, REST API, wwwroot
src/FanControl.Tray       notification-area app: service lifecycle, install menu, tooltip
src/FanControl.Cli        console tool for probes and verification against a live BMC
web/                      Vue 3 + TypeScript + Vite front end, bilingual (web/src/lib/i18n.ts)
tools/                    PowerShell hardware probes and package verification scripts
docs/                     feasibility report (measured facts), installation guide
```

## Safety notes

- Any duty change is a hardware change: probes first verify read-only paths, writes go through
  a deliberately nonexistent channel before real ones, and tests restore the initial setpoint.
- The web interface listens only on `127.0.0.1`; it is not reachable from other machines.
- Channels that do not respond to PWM are blocked by the probe, not silently accepted.