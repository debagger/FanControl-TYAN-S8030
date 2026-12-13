# FanControl — installation and operation

An application for controlling the fans of the **TYAN S8030GM2NE** board from Windows.
Reads BMC sensors directly through the IPMI driver and sets the PWM duty.

## Requirements

| | |
|---|---|
| OS | Windows 10 / 11, x64 |
| Board | TYAN S8030GM2NE (others are not supported) |
| What to install | **nothing** — .NET, Node, and VC++ Redist are not required |
| Rights | administrator — only for installing and starting the service |

Verified on Windows 10 Pro 19045, BIOS V4.04, BMC 6.02.

## Folder contents

| File | Purpose |
|---|---|
| `FanControl.Tray.exe` | tray icon — work starts here |
| `FanControl.Service.exe` | service: sensor polling, API, web interface |
| `wwwroot\` | web interface |
| the rest | .NET runtime — do not delete |

Both exes must sit in the same folder: the tray looks for the service next to itself, and only then
the install service item is available in its menu.

## Installation

### Automatically (recommended)

From the build folder, in PowerShell as administrator:

```powershell
tools\install-service.ps1
```

The script copies the package from `publish\app` to `C:\Program Files\FanControl`, registers
the `FanControlService` service with autostart and restart on failure, starts it, and creates
a tray shortcut in the user's startup. Settings and logs stay in
`%ProgramData%\FanControl` and survive reinstallation.

Parameters: `-Source` (package folder), `-Target` (where to install), `-SkipTrayAutostart`.

### Manually

1. Copy the whole folder to a local disk, e.g. to `C:\Program Files\FanControl`.
   Do not run from an archive or a network drive.

2. Run `FanControl.Tray.exe`. A fan icon appears in the notification area.
   Windows may place it in the overflow — click `^` left of the clock and drag
   the icon to the panel.

3. Tray menu → **"Install service…"** → confirm the UAC prompt.
   The service is registered as `FanControlService` with automatic start at boot.

4. Tray menu → **"Start service"**.

5. Tray menu → **"Open interface"** (or open <http://127.0.0.1:5080> in a browser).

From now on the service starts with the system, the tray is only needed for monitoring
and manual control. Running the exe manually is no longer required. To make the tray appear
after sign-in, put a shortcut to `FanControl.Tray.exe` in startup
(`shell:startup`) — the install script does this itself.

## Checking that everything works

- The icon tooltip shows `CPU …°C · … RPM` — the service is responding.
- In the web interface the "Temperatures", "Fans", "Voltages" blocks are filled in,
  and a chart is drawn. **51 sensors** are expected.
- In the UI header: `TYAN S8030GM2NE · BMC 6.02 · IPMI 2.0`.

Check via console:

```powershell
Invoke-RestMethod http://127.0.0.1:5080/api/info
```

## Current limitations

Important to read before changing duty.

- **Automatic regulation is not implemented yet.** The application shows sensors
  and allows setting duty manually; cooling curves are the next stage.
- **The BMC firmware has no "auto" mode.** The command returning control is rejected,
  so the set duty persists after the service stops. Full
  RPM can be restored manually (100 %) or by rebooting the BMC.
- **Only channel 0 is controlled** (`CPU_FAN`). `SYS_FAN_1` is a 3-pin fan,
  PWM does not affect it; the other channels are not verified.
- The web interface listens only on `127.0.0.1` — it is unreachable from other machines.

## Uninstall

1. Tray menu → **"Stop service"**.
2. Tray menu → **"Uninstall service…"**.
3. Exit the tray, then delete the folder.

## If something does not work

| Symptom | Cause and fix |
|---|---|
| The icon is not visible | It is in the overflow: click `^` and pin it by dragging |
| "IPMI unavailable" in the UI | The service is not running or not running as `LocalSystem`. Check "Start service" |
| "service is not responding" in the tooltip | The service is stopped or port 5080 is taken by another process |
| The "Install service" item is gray | There is no `FanControl.Service.exe` next to the tray — the folder was not copied entirely |
| Installation does not work | The UAC prompt was declined; repeat the menu item |
| Sensors are there, RPM does not change | Expected for 3-pin fans and for channels other than 0 |