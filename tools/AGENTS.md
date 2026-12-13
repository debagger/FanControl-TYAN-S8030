# tools — hardware verification tools

## Purpose

PowerShell verification scripts: facts about the BMC (KCS channel, OEM command format, channel map,
live telemetry) and build checks (`verify-cli.ps1`, `verify-publish.ps1`,
`verify-package.ps1`). This is the project's evidence base, not auxiliary utilities
"for a rainy day".

## Ownership

Owns the methodology of safe hardware verification. Contains no application logic —
once a fact is confirmed, it is moved into `src/FanControl.Ipmi`.

## Local Contracts

- All scripts require administrator: `#requires -RunAsAdministrator`.
- Read first. Any new check starts with commands that do not change state.
- The format of an unknown command is confirmed on a deliberately **nonexistent channel `0xFF`**:
  this checks the length and parameter parsing, and no fan is touched.
- A script that changes RPM must return the setpoint in `finally` and print the final
  state. Exceptions to this rule — only deliberate experiments described in a comment.
- Each run writes a log next to itself; logs are not committed.
- `verify-package.ps1` includes an endpoint smoke test: all GETs, including `/api/history`,
  plus one POST with a deliberately invalid channel (`/api/fans/99` → 400 before reaching
  IPMI, hardware untouched). `POST /api/fans/all` and probe are not part of the smoke test: they
  change duty on a live fan.
- Scripts are checked for syntax before running:
  `[System.Management.Automation.Language.Parser]::ParseFile(...)`.
- Files containing Cyrillic are saved as UTF-8 **with BOM**: Windows PowerShell 5.1 without a BOM reads
  them as ANSI and parsing fails.

## Work Guidance

- One script — one hypothesis. The name reflects the goal (`probe4-ipmi.ps1`, `test4-map.ps1`).
- `sdr-dump.txt` — a saved dump of 80 SDR records; committed as source data.
- `sel-probe.ps1` — a read-only check of the BMC event log (SEL): `Get SEL Entry` request
  layout, completion codes, log traversal; `sel-probe-output.txt` — measured
  output (2026-12-07). `sel-cli-verify.ps1` — verification of the
  `FanControl.Cli sel` command on the live board; its captured output is regenerated
  after a run and not committed. After a BMC firmware update the probes
  are re-run: the request layout and SEL records are verified facts, not dogma.
- Once the output is moved into the application, the script is not deleted: it serves as
  an independent check that the application does not lie.

## Verification

```powershell
# syntax check of all scripts
Get-ChildItem tools\*.ps1 | ForEach-Object {
  $e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile($_.FullName, [ref]$null, [ref]$e)
  if ($e) { "$($_.Name): $($e[0].Message)" } else { "$($_.Name): OK" }
}
```

## Child DOX Index

No child documents.