# HippoLay

Lightweight, anti-cheat-safe Windows & Linux gaming overlay + 2nd-screen hardware telemetry dashboard.

## Features

- **In-Game Transparent Overlay**: Click-through (`WS_EX_TRANSPARENT`), always-on-top HUD with ETW FPS (`DXGI` / `D3D9` / `DxgKrnl`), GPU/CPU temperature & load (`°C` or `°F`), RAM, Frame Time (`ms`), Network (`↓/↑ Mbps`), and Clock.
- **2nd-Screen Telemetry Dashboard**: Resizable Dark Mode & Day Mode console with smooth 30fps auto-idle gauge animations, live FPS sparkline, Spotify media & per-app volume mixer, Active Target, Session Clock, and Network card.
- **Custom Center Crosshair**: Anti-cheat-safe layered reticle (`Dot`, `Cross`, `Ring`, `Chevron`) with S/M/L sizing and custom color picker.
- **Optional Integrations (All ON/OFF)**:
  - Per-Game Overlay Profiles (remembers corner, color, and layout per `.exe`)
  - Auto High-Performance Windows Power Plan switcher
  - Thermal Alerts (`75°C` / `85°C` / `92°C`)
  - Match Benchmark CSV Logger (`Documents\HippoLay Benchmarks\`)
  - Discord Rich Presence (local IPC)
- **GitHub Releases Auto-Updater**: Checks `owner/repo` on GitHub Releases, prompts `Yes, Install` / `Later`, and runs the Inno Setup installer cleanly.

## Hotkeys

| Shortcut | Action |
|---|---|
| `Ctrl+Shift+F10` | Toggle In-Game Overlay |
| `Ctrl+Shift+F11` | Cycle Screen Corner |
| `Ctrl+Shift+F9` | Toggle Accent Color / White |
| `Ctrl+Shift+F12` | Toggle Dashboard Window |

## Building from Source (Windows)

Requires **.NET 8 SDK** and **Inno Setup 6** (optional, for `Hippolay-Setup-*.exe`):

```powershell
# 1. Build standalone single-file executable
dotnet publish SteamMetricsOverlay.csproj -f net8.0-windows -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o publish\win-x64

# 2. Build Windows Installer (outputs dist\Hippolay-Setup-<version>.exe)
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\SteamMetricsOverlay.iss
```

## Laptop ↔ Desktop Workflow (Git + GitHub Releases)

1. **Edit on Laptop**: make changes, commit, and push:
   ```powershell
   git add .
   git commit -m "Describe your change"
   git push
   ```
2. **Publish an Update for Auto-Updater**: tag a version (e.g. `v2.10.0`) and push the tag — `.github/workflows/release.yml` automatically builds `Hippolay-Setup-<version>.exe` and attaches it to a GitHub Release:
   ```powershell
   git tag v2.10.0
   git push origin v2.10.0
   ```
3. **Test on Desktop**:
   - Pull code changes anytime with `git pull`, **or**
   - In HippoLay → **Settings → Updates → Set Source...**, enter `your-username/HippoLay` and click **Check Updates** to auto-download and install the latest GitHub Release.

## Diagnostics

- Runtime & update errors are logged to `%APPDATA%\SteamMetricsOverlay\hippolay.log` (accessible via **Settings → Updates → View Error Log**).
- If Desktop CPU temperatures show `N/A`, disable **Safe Anti-Cheat Mode** in **Game & Perf** and click **Enable Temps** on the CPU card (or run the installer once) to register the UAC-free `HippoLayElevated` task.
