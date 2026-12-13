# FanControl.Core — domain model

## Purpose

Pure logic with no Windows dependency: sensor models and a regulator for a single fan
that turns temperatures into PWM duty.

## Ownership

Owns the setpoint calculation rules and the types exchanged between layers.
Does not own hardware access or placement configuration.

## Local Contracts

- References to `System.Management`, `Microsoft.Win32`, and any Windows APIs are forbidden.
  The project must build and test on any platform.
- Missing data is **not** "cold". `NaN` and a missing sensor mean loss of control and lead
  to 100 %, not to the minimum duty.
- The fan's target duty is the **maximum over its temperature sources**.
  Averaging is forbidden: it hides the overheating of a single component.
- A source below its threshold requires nothing. Above the threshold the target grows toward 100 %:
  with `BandC = 0` — immediately 100 % (a step), with `BandC > 0` — linearly from `MinPercent`
  to 100 % over the band width. The step gives a limit cycle, the band gives stable
  intermediate RPM; the choice is set by config, step by default.
- Smoothness is ensured by **rate limiting**, not by smoothing the target:
  rise 1.7 %/s (full travel in a minute), fall 0.85 %/s (in two minutes).
  The fall is slower because BMC RPM telemetry lags by 2–6 s.
- `CriticalC` must be above every source threshold, otherwise the protection would trigger
  before normal regulation. On reaching `CriticalC` the fan goes to 100 %
  **immediately, bypassing the rate limit**.
- The initial state is unknown, so the regulator starts at 100 % and comes down
  slowly: a sudden cooling drop is unacceptable.
- `IFanActuator` operates only on `(channel, duty)` and knows nothing about
  which physical fan is on the channel.

## Work Guidance

- Any new calculation rule is covered by a test in `tests/FanControl.Core.Tests`.
  This layer's logic is deterministic, so it is verified without hardware.
- Public types are `sealed`, immutable where possible; records for values.
- Validation of input settings happens at the boundary (`FanSettings.Validate`); inside the calculation
  we trust the invariants.

## Verification

```powershell
dotnet test tests/FanControl.Core.Tests -c Release
dotnet build src/FanControl.Core -c Release
```

Expected: all tests pass, build without warnings.

## Child DOX Index

No child documents.