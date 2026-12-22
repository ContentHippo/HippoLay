# HippoLay project guide
HippoLay is a lightweight gaming overlay and second-screen telemetry dashboard. Windows uses C#/.NET 8 Windows Forms (net8.0-windows, win-x64); Linux uses a separate net8.0 console and local web dashboard in src/Linux/LinuxApp.cs.
## Key locations
- HippoLay.csproj: targets, dependencies and version.
- src/UI/DashboardForm.cs: dashboard and settings UI.
- src/UI/HudDesignerForm.cs: HUD layout designer.
- installer/HippoLay.iss: Inno Setup 6 installer.
- build.ps1: Windows publish and installer.
- docs/validate-source.ps1: source regression checks.
- docs/test-installer-upgrade.ps1: installer upgrade checks.
- .github/workflows/validate.yml: CI and release automation.
## Constraints
Windows HUD uses ETW and hardware telemetry, not game injection. Preserve click-through behavior, per-monitor DPI, ultrawide layouts, settings persistence and updater integrity checks. Linux does not provide the Windows HUD.
## Validation
Use PowerShell 7 to run ./docs/validate-source.ps1. On Windows with .NET 8 run ./build.ps1 -SkipInstaller for a publish, or ./build.ps1 with Inno Setup 6 for an installer. Inspect CI for current upgrade test parameters. Keep project and installer versions aligned for authorized releases. See README.md for logs and troubleshooting.
