# FanControl.Service — service, regulation loop, API, and web interface

## Purpose

The entry point for continuous operation: a Windows service under `LocalSystem` runs the
regulation loop and serves the HTTP API with the web interface on a loopback address.

## Ownership

Owns the service lifecycle, the regulation loop, settings storage, the HTTP contract,
and static file serving. Does not own the setpoint calculation rules (`Core`) or the BMC protocol (`Ipmi`).

## Local Contracts

- Runs as a service (`Microsoft.Extensions.Hosting.WindowsServices`), but must also
  work from the console for debugging.
- `ContentRootPath` is bound to `AppContext.BaseDirectory` when the process runs
  under the SCM: the service's working directory is `C:\Windows\System32`.
- `wwwroot` must physically be present in the build and publish directories.
  The .NET 10 Web SDK does not copy it to output, so an explicit
  `Content Update` with `CopyToOutputDirectory`/`CopyToPublishDirectory` is declared in `.csproj`.
- HTTP listens only on `http://127.0.0.1:5080`. This is a local administrative
  surface, not a network service.
- **Regulation starts immediately on service start.** There is no separate "enable".
  Only fans with temperature sources are controlled; channels without sources
  are not touched by the service at all, so manual settings are not overridden.
- **Settings** — `%ProgramData%\FanControl\settings.json`, written atomically (temp
  file + `Move`). A broken file is not silently overwritten: a copy
  `settings.json.bad-*` is kept alongside and default values are applied.
- The service **does not interpret** the `ui` node in settings and preserves it as is — this is the place
  for web interface settings.
- A fan's mode is determined by the presence of sources: sources exist and `mode = auto` —
  auto-regulation, and manual writes for the channel are **forbidden** (API returns 400).
  Otherwise the channel is manual and the loop does not touch it.
- **Every endpoint parameter must be registered in DI.** In .NET 10,
  an unregistered complex parameter is treated as the request body, route table
  construction fails, and 500 starts being returned by **all** endpoints, not just the broken one.
- Stopping the service moves controlled channels to 100 %: the BMC firmware will not return
  control on its own, so "as it was" is unacceptable.
- Missing IPMI does not prevent startup: `IpmiAccessor` remembers the failure reason,
  and the API reports it via `ipmiAvailable=false` and the `error` field.
- **Channel probe** (`ChannelProbe`) changes duty 100 → 30 % with 9 s pauses
  (telemetry lags by 2–6 s), compares RPM, and restores the saved manual
  duty in `finally`. A channel in auto mode is not probed: the loop would override the setpoint.
  The result is written to `settings.json` (`capability`) and reused by the UI.
- **Startup probe** (`StartupProbe`): 20 s after service start, channels without a verdict
  and those marked uncontrolled are checked; channels under auto-regulation
  are skipped — the loop owns the setpoint there. Hardware may have been replaced while the service was down,
  and a stale verdict would block a working channel. The first run fills the table
  in full (~20 s per channel), afterwards only blocked ones are rechecked: for them it is
  silent, and working channels would spin up to 100 % on every boot.
- `CPU_FAN` stays `Unknown` while the channel is in auto mode: the probe does not touch it.
- The regulation log is CSV at `%ProgramData%\FanControl\logs\control-YYYYMMDD.csv`,
  one line per channel per tick. This is the only way to check for oscillations
  and tune the band.
- **Sensor reading history** — `SensorHistoryStore`: a 24-hour in-memory ring buffer
  + daily CSVs at `%ProgramData%\FanControl\history\sensor-YYYYMMDD.csv`
  (the date in the name is recomputed on every flush; format `timestamp;sensorId;value`,
  ISO 8601 with offset). The ring is the only source for `/api/history`: CSVs are not
  read on requests, IO is excluded from the request path.
- The history sampling point is `SensorSampler.Refresh()` (covers both callers: the
  regulation loop and the API fallback). One timestamp for the whole snapshot: per-sensor
  CIM provider labels (enumeration takes seconds) would smear the snapshot across neighboring
  buckets. `Record()` never throws and is called outside the sampler's failsafe try/catch:
  a history failure must not turn into a cooling failure. CSV IO is performed
  only by the store's background loop, never under `SensorSampler._gate`.
- Buckets are aligned to wall-clock boundaries (multiples of 10 s), aggregation for a large
  `interval` is unweighted (mean of means, deliberately). The API returns only closed
  buckets: the background loop (5 s tick) closes stale buckets too — otherwise during IPMI-down
  the last bucket is invisible. A single tick failure is survived by the loop (IOException is logged,
  the CSV queue accumulates and is flushed on the next tick).
- Retention — 24 hours: files whose date is older than `date(now − 24h)` are deleted; today's
  and yesterday's files always remain (yesterday's is needed for tail loading), up to ~40 MB on disk.
  Tail loading at startup — strictly in chronological order (yesterday's file →
  today's): the reverse order would overwrite today's data with yesterday's. Broken and
  truncated lines are skipped; lines older than the sensor's last accepted timestamp
  are skipped (a system clock step back will not scramble the ring).
- During IPMI-down there are no records: `Tick()` exits before `Refresh()`, an empty snapshot is not
  written. A gap on the chart is indistinguishable from "the service was off" — an accepted
  limitation, heartbeat markers are deliberately not introduced.
- After a service restart, before the first snapshot, metadata for sensors absent from the
  current snapshot is unknown (the CSV stores no names) — accepted: window ≤ one tick.
- `/api/history`: `from`/`to` are bound as `string?` and parsed manually: a strict
  regex check of ISO 8601 with a required offset (`Z` or `±hh:mm`, fractional
  second 1–7 digits), then `Parse` of the already-validated string; no offset — 400.
  `TryParseExact` with the roundtrip format O is not used: it rejects the 3-digit
  fractional part sent by the client's `Date.toISOString()`. The default is
  the last 60 minutes; `from` without `to` — up to now, `to` without `from` — a window
  back. `interval < 10` — clamping, `to < from` — 400. Unknown ids in `sensors=`
  are ignored (200 with series only for known ones); a range entirely older than retention
  — 200 with empty series. The response contains sensor metadata (`id`, `name`, `kind`,
  `unit`) from the store's registry — without relying on the current snapshot.
- History DI: `SensorHistoryStore` is registered with a singleton factory (the constructor
  takes an optional directory), the hosted registration **explicitly reuses** the same instance
  (`AddHostedService(sp => sp.GetRequiredService<SensorHistoryStore>())`):
  `AddHostedService<T>()` would create a second instance under any registration order,
  and the ring data would diverge between the endpoint and the background loop. `TimeProvider.System`
  is registered separately (base framework, since .NET 8; no packages needed).
- **BMC SEL (system event log)** — read-only, through `IpmiSelReader` (`FanControl.Ipmi`);
  protocol details and record layout — in `FanControl.Ipmi/AGENTS.md`. The journal lives in
  the service's memory: `SelJournalCache` (hosted, singleton factory; the hosted registration explicitly
  reuses the same instance — the `SensorHistoryStore` lesson). At service start the journal
  is read in the background: first the fresh records (tail, ~300), then older history in chunks
  with pauses — the KCS channel share is limited, the regulation loop does not starve. Then every
  60 s (`DefaultPollIntervalSeconds`) — checking for new records: one `Get SEL Info`;
  on record count growth, only the new ones are read to the end (from `lastRecordId`); on decrease
  (journal cleared externally) — a full re-read. A tick failure is not fatal: the next cycle
  retries the read. The endpoints read only memory: `/api/sel/info` — summary from the cache +
  cache state (`empty/loading/ready/rescanning`), record count in the cache, poll interval;
  `/api/sel/entries?limit=N` — a slice from memory (limit up to `MaxPageSize`), flags
  `loading`/`cachedCount`. Sensor names and threshold values in descriptions are taken from
  the live CIM sensor snapshot per request (`SensorSampler.Get`, the snapshot is usually fresher
  than the poll interval — no blocking traversal); the journal cache stores raw records, so
  labels always match the current sensor state. The field `bmcTimeOffsetSeconds` — the BMC clock's deviation from host UTC
  (equal to the time zone offset: the BMC stores local wall-clock time as a UTC epoch — this is a
  coding quirk, not a clock drift). For a batch of new records, registered `ISelJournalWatcher`s are invoked outside the cache lock
  (once per record) — groundwork for a notification system; the set of implementations is empty until it appears.

## Local Contracts — HTTP API

| Method | Path | Purpose |
|---|---|---|
| GET | `/api/info` | board, BMC firmware, IPMI version, channel availability |
| GET | `/api/sensors` | all sensors in engineering units |
| GET | `/api/history` | sensor reading history: window, granularity, filter by id |
| GET | `/api/sel/info` | BMC event log summary: version, record count, time |
| GET | `/api/sel/entries?limit=N` | BMC event log slice from service memory |
| GET | `/api/profile` | board channels |
| GET | `/api/settings` | current settings |
| PUT | `/api/settings` | replace settings entirely (validation before write) |
| GET | `/api/status` | last tick: setpoint, temperature, per-channel failsafe |
| POST | `/api/fans/{channel}?duty=N` | manual write; only for channels without auto |
| POST | `/api/fans/all?duty=N` | manual write to all channels without auto |
| POST | `/api/channels/{channel}/probe` | check whether the fan responds to PWM (~20 s) |

DTOs are declared at the end of `Program.cs`, enums are serialized as strings
(`JsonStringEnumConverter`). The contract is mirrored in `web/src/types.ts` — change both sides at once.

## Work Guidance

- Add new endpoints with minimal APIs and a pair of DTOs, without controllers.
- Return hardware errors as `503` with `detail`, not `500`: the UI must
  distinguish "sensors are broken" from "nothing to show".
- The loop must survive a single tick failure: the exception is logged, the next tick
  continues working.
- Duty is written only on change: extra BMC requests lengthen the tick.

## Verification

```powershell
dotnet test -c Release                                      # all solution tests
dotnet build src/FanControl.Service -c Release
dotnet publish src/FanControl.Service -c Release -r win-x64 --self-contained true
```

Verification on the live machine (requires administrator):

```powershell
tools\verify-regulation.ps1     # sets CPU_FAN to auto and checks the setpoint ramp-down
tools\verify-package.ps1        # built publish\app folder
```

## Child DOX Index

No child documents.