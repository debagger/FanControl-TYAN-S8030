# src — solution composition

## Purpose

The source code of the .NET solution `FanControl`. The layering is set up so that adding
new sensors, channels, or control methods does not affect existing code.

## Ownership

This document owns the project composition, their dependencies, and shared build conventions.
Each project's local rules live in its own `AGENTS.md`.

## Local Contracts

| Project | Purpose | Depends on |
|---|---|---|
| `FanControl.Core` | sensor models, fan regulator; no Windows dependency | — |
| `FanControl.Ipmi` | KCS transport, OEM PWM driver, CIM sensors | Core, `System.Management` |
| `FanControl.Service` | Windows service + Kestrel + web interface | Core, Ipmi |
| `FanControl.Tray` | notification area icon, service start/stop | SCM, loopback HTTP |
| `FanControl.Cli` | channel and sensor diagnostics | Core, Ipmi |

Rules:

- `Core` references neither `System.Management` nor `Microsoft.Win32` — it must
  remain testable and portable.
- Everything that knows about `0x2E/0x44`, `0xCA2`, and Windows devices lives in `Ipmi` or above.
- Target platform: `net10.0` for `Core`, `net10.0-windows` for the rest.
- Centralized build properties (TFM, package versions, publish profile) are defined
  in `Directory.Build.props` if duplicates appear.

## Work Guidance

- A new project is added to `FanControl.slnx` and to the table above.
- Domain logic tests live in `tests/FanControl.Core.Tests`, settings storage tests —
  in `tests/FanControl.Service.Tests` (outside `src`: this is not shipped code).
- Self-contained publishing is verified only after the whole solution is built.
- Do not duplicate logic between `Service` and `Cli`: both entry points use the `Core`/`Ipmi` layers.

## Verification

```powershell
dotnet build -c Release
dotnet publish src/FanControl.Service -c Release -r win-x64 --self-contained true
```

## Child DOX Index

- [`FanControl.Core/AGENTS.md`](FanControl.Core/AGENTS.md) — sensor models and fan regulator.
- [`FanControl.Ipmi/AGENTS.md`](FanControl.Ipmi/AGENTS.md) — transport and all protocol details.
- [`FanControl.Service/AGENTS.md`](FanControl.Service/AGENTS.md) — service, HTTP API, publishing.
- [`FanControl.Tray/AGENTS.md`](FanControl.Tray/AGENTS.md) — tray icon and service management.
- [`FanControl.Cli/AGENTS.md`](FanControl.Cli/AGENTS.md) — diagnostic commands.