# docs — long-lived documents

## Purpose

Documents that remain useful after the task is done: the feasibility report,
accepted architecture decisions, the operations guide.

## Ownership

Owns long-lived knowledge about hardware and decisions. Does not duplicate development rules —
they are in the root `AGENTS.md` and in the projects' `AGENTS.md`.

## Local Contracts

- `feasibility.md` — **the measured base**: facts obtained on the live board, with commands
  and numbers. A discrepancy with reality means the document is outdated and it is corrected.
- `installation.md` — instructions for the end user. Source of truth: at build time
  `build.ps1` copies it to `publish\README.md` and `publish\app\README.md`, so edit
  only here, the copies are not edited manually.
- A document describes the current state, not the history of attempts. Chronology and "we first
  thought so" are removed.
- All numbers (RPM, temperatures, completion codes) must be reproducible
  with commands from `tools/` or `FanControl.Cli`.

## Work Guidance

- Create a new document when knowledge outlives the current task and does not fit
  in the project's `AGENTS.md`.
- Diagrams and tables are preferred over paragraphs: documents are read selectively.
- Language — English, units of measurement — metric, temperatures in °C.

## Verification

No checks: documents are not executed. Correctness is confirmed by re-measurement
via `tools/`.

## Child DOX Index

No child documents.