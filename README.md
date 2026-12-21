# HippoLay

A lightweight Windows gaming overlay and second-screen telemetry dashboard, with a separate Linux telemetry console and local web dashboard.

[Download the latest Windows installer](https://github.com/ContentHippo/HippoLay/releases/latest)

## Windows features

- Click-through in-game HUD: ETW FPS, frame-time graph, GPU/CPU load and temperature, RAM, VRAM, power, clocks, network and session clock.
- Dashboard: light/dark modes, configurable telemetry cards, 21:9 and 32:9 layouts, mini-bar mode, and eight colour choices.
- Ultrawide HUD: choose Auto, 16:9, 21:9 or 32:9 for the screen preview; optionally keep HUD inside a central 16:9 safe area.
- Exact HUD placement: open **HUD > Place on screen** or the system tray's **Place HUD on screen**, select your display, drag the HUD over a temporary screen snapshot, and save. Enter X/Y in physical pixels, or use arrows (1 px) and Shift+arrows (10 px). Positions are relative to the active gaming display or centered safe area; the snapshot is discarded when the editor closes. Click a preset corner to return to corner placement.
- Dashboard text fits the available space, including longer game and hardware names, as you resize the window.
- Crosshair editor, per-game profiles, audio mixer, microphone mute, media controls, stopwatch, benchmarks and match recaps.
- Optional hardware sensor elevation, performance power plan, thermal alerts, and Discord presence.

HippoLay uses a separate desktop overlay rather than injecting into game processes. Game and anti-cheat policies differ: use only where the overlay and crosshair are permitted. Some sensors and FPS features depend on hardware, privileges and display mode.

## Code signing policy

HippoLay is MIT-licensed; [third-party components](docs/third-party-notices.md) remain under their own licenses. The current v2.15.0 release is unsigned. Free code signing through SignPath.io with a certificate from SignPath Foundation is being requested; this is not yet active or approved. The planned release policy requires a verified GitHub-hosted build, manual approval by the project owner (reviewer, author and signing approver: [ContentHippo](https://github.com/ContentHippo)), and valid Authenticode signatures on the application, setup and uninstaller. No third-party executables will be re-signed. See [signing setup](docs/code-signing.md) and our [privacy policy](docs/privacy.md).

Windows Smart App Control may block unsigned releases. Do not disable security features merely to install HippoLay. Until a signed release is available, use the release page to check signing status and verify publisher information. Setup's [installation notice](docs/installer-notice.txt) explains the optional driver and system changes.

## Updates and Windows error 32

Use **Settings > Updates > Check Updates** with source `ContentHippo/HippoLay`.
The v2.14.0 updater selects only a matching versioned Windows installer, downloads to a unique staging folder, verifies the asset size and GitHub SHA-256 digest when available, waits for the application and its executable to be released, checks the installer result, and restarts the verified executable.

If an older version reports error 32 (sharing violation), exit HippoLay completely from its tray menu, then manually run the installer downloaded from the official Releases page. Closing the dashboard window alone hides it rather than stopping it. Do not overwrite a running executable.

Logs:
- %APPDATA%\HippoLay\hippolay.log
- %APPDATA%\HippoLay\updater.log
- %APPDATA%\HippoLay\installer.log

## Building

Requires the .NET 8 SDK. Inno Setup 6 is needed for the installer.

```powershell
.\build.ps1
```

Run the lightweight source regression checks (PowerShell 7):

```powershell
.\docs\validate-source.ps1
```

Linux telemetry can be published using the net8.0 target; the Windows GUI and ETW HUD are not Linux features.

## Default hotkeys (Windows)

| Shortcut | Action |
| --- | --- |
| Ctrl+Shift+F8 | Screenshot |
| Ctrl+Shift+F9 | Toggle HUD accent |
| Ctrl+Shift+F10 | Toggle HUD |
| Ctrl+Shift+F11 | Cycle HUD corner |
| Ctrl+Shift+F12 | Toggle dashboard |
| Ctrl+Shift+M | Microphone mute |
| Ctrl+Shift+T | Stopwatch |

The Linux implementation has a separate local browser dashboard.
