# FanControl.Cli — diagnostics

## Purpose

A console tool for working with the BMC without the service: board info, reading sensors,
and setting duty directly. Needed for commissioning and incident analysis.

## Ownership

Owns the set of commands and their output. Contains no protocol logic of its own —
it uses `FanControl.Ipmi` and `FanControl.Core`.

## Local Contracts

- Read commands (`devid`, `sensors`, `sel`) do not change hardware state.
- `sel [info|list N]` — the BMC event log (SEL): `info` is a summary (version, record count,
  add/clear time, BMC clock), `list N` — the first N records with decoding
  (sensor, description, event data). Sensor names and thresholds in `list` are resolved from
  a live snapshot of CIM sensors (one `CimSensorSource.Read()` pass; when CIM is unavailable
  — labels by type and number). Records from the era of unset BMC clocks are marked `*`.
  Reading is chunked; the full log of ~2000 records takes minutes to read (KCS ≈75 ms per call).
- Write commands (`set`, `all`) must print the completion code and its decoding:
  a BMC rejection is an expected outcome for an uncontrolled channel, not a program error.
- Exit codes: `0` success, `1` command error/BMC rejection, `2` other exception,
  `3` IPMI unavailable.
- Requires running as administrator.

## Work Guidance

- Keep new commands as one-liners in the `switch` and extract the body into a separate method.
- Do not add scenarios with loops and timers to the CLI — that is the service's domain.

## Verification

```powershell
dotnet build src/FanControl.Cli -c Release
# elevated:
src\FanControl.Cli\bin\Release\net10.0-windows\FanControl.Cli.exe devid
src\FanControl.Cli\bin\Release\net10.0-windows\FanControl.Cli.exe sensors
tools\verify-cli.ps1
```

## Child DOX Index

No child documents.