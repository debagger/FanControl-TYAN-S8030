# FanControl.Tray — notification area icon

## Purpose

The always-available entry point to the application: the tray icon shows current RPM and
temperature, opens the web interface, and manages the service lifecycle.

## Ownership

Owns only the notification area presentation and service lifecycle commands.
Does not own BMC access or regulation logic.

## Local Contracts

- **The tray never talks to the BMC directly.** Sensors come over loopback HTTP
  (`http://127.0.0.1:5080/api/sensors`), because WMI-IPMI requires administrator rights,
  and the tray must run as an ordinary user.
- The service lifecycle goes through the SCM (`ServiceController`) and `sc.exe`. Changes require
  administrator rights, so calls go through `Process.Start` with `Verb = "runas"`:
  the tray elevates for one action, not entirely.
- The service name is `FanControlService`. The same name is used for install and uninstall.
- The shell limits the tooltip text to 63 characters — long strings are truncated.
- Unhandled exceptions in the applet are unacceptable: any polling failure degrades into the text
  "service is not responding", not into an error dialog.
- The icon is the generated artifact `app.ico`; the source is `tools/generate-icon.ps1`
  (three blades: four read as an "X" at 16 px). Rebuild after editing the script.
- The tray contains no regulation loop and no timers affecting hardware: only API polling
  every 4 s.

## Work Guidance

- Add new menu items in `TrayApplicationContext`, compute availability state
  in `RefreshMenuState()` from SCM status, not from the fact of an API response.
- An item requiring administrator rights must go through `RunElevated`.
- The app is built as `WinExe`, so diagnostics — only through service logs
  and `GET /api/*`, there is no console output.

## Verification

```powershell
dotnet build src/FanControl.Tray -c Release
# run as ordinary user, service — from administrator:
src\FanControl.Tray\bin\Release\net10.0-windows\FanControl.Tray.exe
```

Manual check: the icon in the notification area, tooltip with `CPU …°C · … RPM`,
the menu contains "Open interface", "Start/Stop service", "Install/Uninstall
service", and "Exit". Windows may place a new icon in the overflow (chevron `^`) —
then it should be pinned by dragging.

## Child DOX Index

No child documents.