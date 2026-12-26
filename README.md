# IT8696E GPU Fan Control

Lightweight Windows tray utility to control motherboard PWM fan headers (`SYS_FAN1`, `SYS_FAN2`, etc.) on **ITE IT8696E** Super I/O motherboards using **AMD GPU Hotspot & VRAM temperatures**.

Built for deshrouded GPU setups where replacement PWM fans (e.g. Arctic P12 Pro) are wired to motherboard headers that the BIOS can only link to CPU temperature.

Tested on **Gigabyte B850 AORUS ELITE WIFI7 ICE** (`ITE IT8696E`) + **AMD Radeon RX 9070 XT**.

## Features

- **Direct AMD ADL sensor polling** (`atiadlxx.dll`): reads live GPU Edge, **Hotspot** (Junction), and **VRAM** temperatures with negligible overhead.
- **Per-channel dual curves**: each fan header computes `max(HotspotCurve, VramCurve)` independently.
- **Smooth fan behavior**: configurable temperature hysteresis + asymmetric ramp rates (fast ramp-up, gentle ramp-down).
- **Safe BIOS fallback**: automatically restores BIOS fan control on pause, sleep/suspend, sensor read failure, or exit; forces `100%` PWM on emergency temperature thresholds.
- **Secure Boot & Defender friendly**: uses the WHQL-signed [PawnIO](https://pawnio.eu/) driver via `LibreHardwareMonitorLib` (no unsigned kernel driver or WinRing0).
- **Live tray UI**: color-coded temperature badge, hover tooltip with live temps/PWM/RPM, Pause / Turbo 100% toggles, and automatic hot-reload when editing `config.json`.

## Requirements

1. Windows 10/11 (x64) with Administrator privileges.
2. AMD Radeon GPU with Adrenalin drivers (`atiadlxx.dll`).
3. [PawnIO](https://pawnio.eu/) signed driver:
   ```powershell
   winget install --id namazso.PawnIO --exact
   ```
4. In BIOS (*Smart Fan 6*), set the controlled headers (`SYS_FAN1`, `SYS_FAN2`) to **PWM** mode.

## Build & Run

Run `build.cmd` (or `powershell -ExecutionPolicy Bypass -File build.ps1`).  
It automatically downloads `LibreHardwareMonitorLib 0.9.6` and its dependencies from NuGet, then compiles `bin\GpuFanControl.exe` (~31 KB) using the built-in .NET Framework 4.x / Roslyn `csc.exe` compiler.

Launch `bin\GpuFanControl.exe` — a default `bin\config.json` will be generated on first run.

### Autostart with Windows (no UAC prompt)

- Run `install_autostart.cmd` as Administrator to register an elevated `ONLOGON` scheduled task.
- Run `uninstall_autostart.cmd` as Administrator to remove it.

## Configuration

Edit `bin\config.json` (right-click tray icon → **Ouvrir config.json**). Changes reload automatically on save. See [`config.example.json`](config.example.json) for the full schema.

### Typical Gigabyte IT8696E Channel IDs

| Header     | Control ID                  | RPM ID                  |
|------------|-----------------------------|-------------------------|
| `CPU_FAN`  | `/lpc/it8696e/0/control/0`  | `/lpc/it8696e/0/fan/0`  |
| `SYS_FAN1` | `/lpc/it8696e/0/control/1`  | `/lpc/it8696e/0/fan/1`  |
| `SYS_FAN2` | `/lpc/it8696e/0/control/2`  | `/lpc/it8696e/0/fan/2`  |
| `SYS_FAN3` | `/lpc/it8696e/0/control/3`  | `/lpc/it8696e/0/fan/3`  |
| `CPU_OPT`  | `/lpc/it8696e/0/control/4`  | `/lpc/it8696e/0/fan/4`  |

You can run `bin\GpuFanControl.exe --status` to dump detected GPU temperatures and configured channel status to `bin\status.txt`.
