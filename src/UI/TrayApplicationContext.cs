using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using HippoLay.Models;
using HippoLay.Services;

namespace HippoLay.UI;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly SettingsService _settingsService;
    private OverlaySettings _settings;
    private readonly HardwareMonitorService _hardwareMonitor;
    private readonly EtwFpsMonitorService _fpsMonitor;
    private readonly GameDetectionService _gameDetection;
    private readonly OverlayForm _overlayForm;
    private readonly CrosshairForm _crosshairForm;
    private readonly DashboardForm _dashboardForm;
    private readonly TrayPopupForm _trayPopupForm;
    private readonly NotifyIcon _trayIcon;
    private Icon _dynamicAppIcon;

    private readonly System.Windows.Forms.Timer _uiTimer;
    private readonly CancellationTokenSource _pollCts = new();
    private readonly Task _hardwarePollTask;

    private volatile HardwareSnapshotBox _latestHardware = new(default);
    private SystemMetrics _latestMetrics;
    private int _topmostTickCounter;
    private string _declinedUpdateVersion = string.Empty;
    private bool _updateInProgress;
    private bool _wasGameActive;
    private readonly BenchmarkLogger _benchmarkLogger = new();
    private readonly DiscordRpcHelper _discordRpc = new();
    private readonly GameBoostService _gameBoost = new();
    private readonly MatchSessionTracker _matchTracker = new();
    private readonly System.Diagnostics.Stopwatch _hudStopwatch = new();
    private readonly float[] _hudFrameTimesBuf = new float[48];
    private long _lastMicPollTick = -5000;
    private bool _cachedMicMuted;
    private long _lastThermalAlertMs = -60000;
    private string _activeProfileGame = string.Empty;
    private Screen? _activeGameScreen;
    private string? _lastGameScreenDevice;
    private bool _placingHud;
    private int _trackedGamePid;
    private string? _trackedGameExe;

    public TrayApplicationContext()
    {
        _settingsService = new SettingsService();
        _settings = _settingsService.Load();

        _hardwareMonitor = new HardwareMonitorService(_settings.SafeAntiCheatMode);
        _fpsMonitor = new EtwFpsMonitorService();
        _fpsMonitor.Start();
        _gameDetection = new GameDetectionService(_fpsMonitor);

        _overlayForm = new OverlayForm();
        _crosshairForm = new CrosshairForm();
        _overlayForm.ToggleColorRequested += ToggleGreenWhite;
        _overlayForm.ToggleVisibilityRequested += ToggleVisibility;
        _overlayForm.CycleCornerRequested += CycleCorner;
        _overlayForm.ToggleDashboardRequested += ToggleDashboard;
        _overlayForm.ScreenshotRequested += CaptureGameScreenshot;
        _overlayForm.MicMuteRequested += ToggleGlobalMicMute;
        _overlayForm.StopwatchToggleRequested += ToggleHudStopwatch;

        _dashboardForm = new DashboardForm();
        _dashboardForm.VisibleChanged += (_, _) => SyncMenuChecks();
        _dashboardForm.SettingsChanged += SaveAndRefresh;
        _dashboardForm.PlaceHudRequested += OpenHudPlacementEditor;
        _dashboardForm.AddCustomGameRequested += AddCustomGame;
        _dashboardForm.CheckForUpdatesRequested += () => _ = CheckForUpdatesAsync(interactive: true);
        _dashboardForm.CaptureScreenshotRequested += CaptureGameScreenshot;
        _dashboardForm.ToggleMicMuteRequested += ToggleGlobalMicMute;
        _dashboardForm.ToggleStopwatchRequested += ToggleHudStopwatch;
        _dashboardForm.ResetStopwatchRequested += ResetHudStopwatch;
        _dashboardForm.ExitRequested += ExitThread;

        // Ensure window handle exists so global hotkeys work even if initially hidden
        _ = _overlayForm.Handle;
        _overlayForm.ApplyHotkeyBindings(_settings);

        _dynamicAppIcon = CreateThemedHippoIcon(_settings.ResolveDashboardPalette());
        _dashboardForm.SetWindowIcon(_dynamicAppIcon);

        _trayPopupForm = new TrayPopupForm(
            onOpenDashboard: () => { _dashboardForm.RestoreAndFocus(); _dashboardForm.UpdateMetrics(_latestMetrics, _settings); },
            onOpenSettings: OpenDashboardSettings,
            onPlaceHud: OpenHudPlacementEditor,
            onToggleOverlay: ToggleVisibility,
            onToggleDayMode: isDay => { _settings.IsDayMode = isDay; SaveAndRefresh(); },
            onSetActivationMode: SetActivationMode,
            onToggleStartup: ToggleStartup,
            onCaptureScreenshot: CaptureGameScreenshot,
            onExit: ExitThread
        );

        _trayIcon = new NotifyIcon
        {
            Icon = _dynamicAppIcon,
            Text = "HippoLay — Gaming Telemetry",
            Visible = true
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                _dashboardForm.RestoreAndFocus();
                _dashboardForm.UpdateMetrics(_latestMetrics, _settings);
            }
            else if (e.Button == MouseButtons.Right)
            {
                _trayPopupForm.ShowNearCursor(_settings, _latestMetrics);
            }
        };

        SyncMenuChecks();

        // Poll LibreHardwareMonitor on a dedicated background thread to keep UI thread instant
        _hardwarePollTask = Task.Run(() => HardwarePollingLoop(_pollCts.Token));

        // Render UI at configurable refresh rate (default 500 ms)
        _uiTimer = new System.Windows.Forms.Timer { Interval = Math.Clamp(_settings.RefreshIntervalMs, 250, 5000) };
        _uiTimer.Tick += OnUiTick;
        _uiTimer.Start();

        // Initial render immediately and auto-launch 2nd-screen cockpit
        UpdateMetricsAndRender(forceRedraw: true);
        _dashboardForm.PositionOnPreferredScreen();
        _dashboardForm.RestoreAndFocus();
        _dashboardForm.UpdateMetrics(_latestMetrics, _settings);
        SyncMenuChecks();

        if (_settings.AutoUpdateEnabled && !string.IsNullOrWhiteSpace(_settings.UpdateManifestUrl))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(2500, _pollCts.Token).ConfigureAwait(false);
                    await CheckForUpdatesAsync(interactive: false).ConfigureAwait(false);
                }
                catch { }
            });
        }
    }

    private async Task HardwarePollingLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                HardwareSnapshot snap = _hardwareMonitor.Poll();
                _latestHardware = new HardwareSnapshotBox(snap);
            }
            catch
            {
                // Ignore transient hardware poll errors
            }

            try
            {
                int delay = Math.Clamp(_settings.RefreshIntervalMs, 500, 5000);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void OnUiTick(object? sender, EventArgs e)
    {
        UpdateMetricsAndRender(forceRedraw: false);

        // Re-assert HWND_TOPMOST every ~2.5s without stealing focus
        _topmostTickCounter++;
        if (_topmostTickCounter >= 5)
        {
            _topmostTickCounter = 0;
            _overlayForm.EnsureTopMost();
        }
    }

    private void UpdateMetricsAndRender(bool forceRedraw)
    {
        HardwareSnapshot hw = _latestHardware.Value;
        bool shouldShowOverlay = _gameDetection.ShouldDisplayOverlay(_settings, out string? activeExe, out Screen? activeScreen, out int activeGamePid);
        _activeGameScreen = activeScreen;
        if (shouldShowOverlay && activeGamePid > 4 && activeScreen is not null)
            _lastGameScreenDevice = activeScreen.DeviceName;
        _dashboardForm.GameScreenBounds = activeScreen?.Bounds;

        int fpsTargetPid = 0;
        if (shouldShowOverlay && activeGamePid > 4)
        {
            if (_trackedGamePid != activeGamePid)
            {
                _trackedGamePid = activeGamePid;
                _trackedGameExe = activeExe;
                _dashboardForm.ResetFpsStatsForNewGame();
            }
            fpsTargetPid = activeGamePid;
        }
        else if (_trackedGamePid > 4 && _fpsMonitor.IsPidPresenting(_trackedGamePid))
        {
            // Keep tracking verified game on 2nd-screen Dashboard while game continues rendering
            fpsTargetPid = _trackedGamePid;
            if (string.IsNullOrWhiteSpace(activeExe))
            {
                activeExe = _trackedGameExe;
            }
        }
        else
        {
            _trackedGamePid = 0;
            _trackedGameExe = null;
        }

        FpsSample fpsSample = fpsTargetPid > 4 ? _fpsMonitor.GetFpsForPid(fpsTargetPid) : default;
        int? fps = fpsSample.Fps;
        // Use only measured individual-frame statistics; sampled FPS is not a percentile.
        int? onePctLow = fpsSample.OnePctLowFps;
        float? frameTimeMs = fpsSample.FrameTimeMs.HasValue
            ? (float)fpsSample.FrameTimeMs.Value
            : (fps is > 0 ? 1000f / fps.Value : null);

        long nowTick = Environment.TickCount64;
        if (nowTick - _lastMicPollTick >= 1500)
        {
            _lastMicPollTick = nowTick;
            SpotifyAudioMixer.TryGetMicState(out _, out _cachedMicMuted);
        }

        _latestMetrics = new SystemMetrics(
            Fps: fps,
            GpuTempC: hw.GpuTempC,
            GpuUsagePct: hw.GpuUsagePct,
            CpuTempC: hw.CpuTempC,
            CpuUsagePct: hw.CpuUsagePct,
            RamUsedGb: hw.RamUsedGb,
            RamTotalGb: hw.RamTotalGb,
            RamUsagePct: hw.RamUsagePct,
            IsEtwActive: _fpsMonitor.IsActive,
            ActiveProcessName: activeExe,
            IsGameDetected: (shouldShowOverlay && _settings.Visible) || fpsTargetPid > 4,
            PingMs: hw.PingMs,
            NetDownMbps: hw.NetDownMbps,
            NetUpMbps: hw.NetUpMbps,
            IsIntegratedGpu: hw.IsIntegratedGpu,
            GpuName: hw.GpuName,
            CpuName: hw.CpuName,
            OnePctLowFps: onePctLow,
            FrameTimeMs: frameTimeMs,
            PointOnePctLowFps: fpsSample.PointOnePctLowFps,
            GpuVramUsedGb: hw.GpuVramUsedGb,
            GpuVramTotalGb: hw.GpuVramTotalGb,
            GpuPowerW: hw.GpuPowerW,
            GpuClockMhz: hw.GpuClockMhz,
            GpuFanPct: hw.GpuFanPct,
            CpuPowerW: hw.CpuPowerW,
            CpuClockMhz: hw.CpuClockMhz,
            SsdTempC: hw.SsdTempC,
            DriveFreeGb: hw.DriveFreeGb,
            DriveTotalGb: hw.DriveTotalGb,
            DriveLabel: hw.DriveLabel,
            IsMicMuted: _cachedMicMuted
        );

        bool gameActiveNow = shouldShowOverlay && _settings.Visible;

        if (_settings.PerGameProfilesEnabled && gameActiveNow && !string.IsNullOrWhiteSpace(activeExe))
        {
            if (!string.Equals(_activeProfileGame, activeExe, StringComparison.OrdinalIgnoreCase))
            {
                _activeProfileGame = activeExe;
                if (_settings.GameProfiles.TryGetValue(activeExe, out GameOverlayProfile? prof))
                {
                    _settings.Corner = prof.Corner;
                    _settings.UseCustomHudPosition = prof.UseCustomHudPosition;
                    _settings.HudOffsetX = prof.HudOffsetX;
                    _settings.HudOffsetY = prof.HudOffsetY;
                    _settings.ColorTheme = prof.ColorTheme;
                    _settings.LayoutMode = prof.LayoutMode;
                }
            }
        }
        else if (!gameActiveNow)
        {
            _activeProfileGame = string.Empty;
        }

        if (_settings.AutoPowerPlanEnabled)
        {
            if (gameActiveNow) PowerPlanHelper.ActivateHighPerformance();
            else PowerPlanHelper.RestoreOriginal();
        }
        else
        {
            PowerPlanHelper.RestoreOriginal();
        }

        if (_settings.AutoGameBoostEnabled && fpsTargetPid > 4)
        {
            _gameBoost.Engage(fpsTargetPid);
        }
        else
        {
            _gameBoost.Restore();
        }

        if (fpsTargetPid > 4 && !string.IsNullOrWhiteSpace(activeExe))
        {
            _matchTracker.RecordTick(activeExe, _latestMetrics);
        }
        else
        {
            MatchRecapSnapshot? recap = _matchTracker.FlushOnGameExit();
            if (recap is not null && _settings.ShowMatchRecapOnExit)
            {
                _dashboardForm.ShowMatchRecap(recap);
            }
        }

        if (_settings.BenchmarkLoggingEnabled && gameActiveNow && !string.IsNullOrWhiteSpace(activeExe))
        {
            _benchmarkLogger.RecordSample(Path.GetFileNameWithoutExtension(activeExe), _latestMetrics);
        }
        else
        {
            _benchmarkLogger.FlushSessionCsv();
        }

        if (_settings.ThermalAlertsEnabled &&
            ((hw.GpuTempC.HasValue && hw.GpuTempC.Value >= _settings.ThermalAlertThresholdC) ||
             (hw.CpuTempC.HasValue && hw.CpuTempC.Value >= _settings.ThermalAlertThresholdC)))
        {
            long now = Environment.TickCount64;
            if (now - _lastThermalAlertMs >= 60000)
            {
                _lastThermalAlertMs = now;
                AudioCueService.PlayThermalAlert(_settings.AudioFeedbackEnabled);
                _trayIcon.ShowBalloonTip(3500, "HippoLay Thermal Alert",
                    $"High temp detected (GPU: {hw.GpuTempC:0}\u00B0C, CPU: {hw.CpuTempC:0}\u00B0C)", ToolTipIcon.Warning);
            }
        }

        if (_settings.DiscordRpcEnabled)
        {
            _discordRpc.UpdateIfDue(gameActiveNow ? activeExe : null, _latestMetrics);
        }
        else
        {
            _discordRpc.Clear();
        }

        if (gameActiveNow && !_wasGameActive)
        {
            AudioCueService.PlayGameHooked(_settings.AudioFeedbackEnabled);
        }

        if (_settings.AutoMinimizeOnGame && gameActiveNow != _wasGameActive)
        {
            if (gameActiveNow && _dashboardForm.Visible)
            {
                _dashboardForm.Hide();
            }
            else if (!gameActiveNow && !_dashboardForm.Visible)
            {
                _dashboardForm.RestoreAndFocus();
            }
        }
        _wasGameActive = gameActiveNow;

        _dashboardForm.SetStopwatchState(_hudStopwatch.IsRunning, _hudStopwatch.Elapsed);
        if (_dashboardForm.Visible)
        {
            _dashboardForm.UpdateMetrics(_latestMetrics, _settings);
        }

        _crosshairForm.RenderCrosshair(shouldShowOverlay, _settings, _activeGameScreen);

        if (!shouldShowOverlay)
        {
            _overlayForm.RenderOverlay(string.Empty, _settings, forceRedraw, _activeGameScreen);
            return;
        }

        int? hudLow = _latestMetrics.OnePctLowFps;
        string text = FormatMetrics(_latestMetrics, _settings, hudLow, _hudStopwatch.IsRunning, _hudStopwatch.Elapsed);
        int ftCount = _settings.ShowOverlayFrameGraph && fpsTargetPid > 4
            ? _fpsMonitor.CopyRecentFrameTimes(fpsTargetPid, _hudFrameTimesBuf)
            : 0;
        _overlayForm.RenderOverlay(
            text,
            _settings,
            forceRedraw,
            _activeGameScreen,
            ftCount >= 4 ? _hudFrameTimesBuf.AsSpan(0, ftCount) : default);
    }

    private void CaptureGameScreenshot()
    {
        string? saved = SystemQolService.CaptureScreenshot(_activeGameScreen);
        if (!string.IsNullOrEmpty(saved))
        {
            AudioCueService.PlayScreenshot(_settings.AudioFeedbackEnabled);
            _dashboardForm.NotifyScreenshotSaved();
        }
    }

    private void ToggleGlobalMicMute()
    {
        if (SpotifyAudioMixer.ToggleMicMute(out bool nowMuted))
        {
            _cachedMicMuted = nowMuted;
            _lastMicPollTick = Environment.TickCount64;
            AudioCueService.PlayMicToggle(_settings.AudioFeedbackEnabled, nowMuted);
            UpdateMetricsAndRender(forceRedraw: true);
        }
    }

    private void ToggleHudStopwatch()
    {
        if (_hudStopwatch.IsRunning) _hudStopwatch.Stop();
        else _hudStopwatch.Start();
        AudioCueService.PlayClick(_settings.AudioFeedbackEnabled);
        UpdateMetricsAndRender(forceRedraw: true);
    }

    private void ResetHudStopwatch()
    {
        _hudStopwatch.Reset();
        AudioCueService.PlayClick(_settings.AudioFeedbackEnabled);
        UpdateMetricsAndRender(forceRedraw: true);
    }

    private static string FormatMetrics(
        SystemMetrics m,
        OverlaySettings s,
        int? onePctLow = null,
        bool stopwatchRunning = false,
        TimeSpan stopwatchElapsed = default)
    {
        var parts = new List<string>(9);
        bool single = s.LayoutMode == OverlayLayoutMode.SingleLine;

        if (s.ShowFps)
        {
            string fpsVal = m.Fps.HasValue ? m.Fps.Value.ToString(CultureInfo.InvariantCulture) : "--";
            string lowSuffix = s.ShowOnePctLowInOverlay && onePctLow.HasValue ? $" (1% {onePctLow.Value})" : string.Empty;
            string low01Suffix = s.ShowPointOnePctLowInOverlay && m.PointOnePctLowFps is > 0
                ? $" (0.1% {m.PointOnePctLowFps.Value})"
                : string.Empty;
            string ftVal = m.FrameTimeMs.HasValue
                ? m.FrameTimeMs.Value.ToString("0.0", CultureInfo.InvariantCulture)
                : (m.Fps is > 0 ? (1000.0 / m.Fps.Value).ToString("0.0", CultureInfo.InvariantCulture) : "0.0");
            string ftSuffix = s.ShowFrameTimeInOverlay && m.Fps is > 0
                ? $" ({ftVal}ms)"
                : string.Empty;
            parts.Add(single ? $"FPS {fpsVal}{lowSuffix}{low01Suffix}{ftSuffix}" : $"FPS  {fpsVal}{lowSuffix}{low01Suffix}{ftSuffix}");
        }

        if (s.ShowGpu)
        {
            string load = m.GpuUsagePct.HasValue ? $"{Math.Round(m.GpuUsagePct.Value):0}%" : "--%";
            if (m.IsIntegratedGpu && !m.GpuTempC.HasValue)
            {
                parts.Add(single ? $"iGPU {load}" : $"iGPU  {load,4}");
            }
            else
            {
                string temp = FormatTemp(m.GpuTempC, s.UseFahrenheit);
                parts.Add(single ? $"GPU {temp} {load}" : $"GPU  {temp,4}  {load,4}");
            }
        }

        if (s.ShowCpu)
        {
            string temp = FormatTemp(m.CpuTempC, s.UseFahrenheit);
            string load = m.CpuUsagePct.HasValue ? $"{Math.Round(m.CpuUsagePct.Value):0}%" : "--%";
            parts.Add(single ? $"CPU {temp} {load}" : $"CPU  {temp,4}  {load,4}");
        }

        if (s.ShowVramInOverlay && m.GpuVramUsedGb.HasValue)
        {
            string vUsed = m.GpuVramUsedGb.Value.ToString("0.0", CultureInfo.InvariantCulture);
            string vText = m.GpuVramTotalGb is > 0f
                ? $"{vUsed}/{Math.Round(m.GpuVramTotalGb.Value):0}GB"
                : $"{vUsed}GB";
            parts.Add(single ? $"VRAM {vText}" : $"VRAM {vText}");
        }

        if (s.ShowPowerInOverlay && (m.GpuPowerW.HasValue || m.CpuPowerW.HasValue))
        {
            string gp = m.GpuPowerW.HasValue ? $"{Math.Round(m.GpuPowerW.Value):0}W" : "--W";
            string cp = m.CpuPowerW.HasValue ? $"{Math.Round(m.CpuPowerW.Value):0}W" : "--W";
            parts.Add(single ? $"PWR {gp}/{cp}" : $"PWR  G:{gp} C:{cp}");
        }

        if (s.ShowRam)
        {
            string ramText = FormatRam(m, s.RamFormat);
            parts.Add(single ? $"RAM {ramText}" : $"RAM  {ramText}");
        }

        if (s.ShowPing)
        {
            string pingText = m.PingMs.HasValue ? $"{m.PingMs.Value}ms" : "--ms";
            parts.Add(single ? $"PING {pingText}" : $"PING {pingText}");
        }

        if (s.ShowNetworkInOverlay)
        {
            string dn = m.NetDownMbps.HasValue ? m.NetDownMbps.Value.ToString("0.0", CultureInfo.InvariantCulture) : "0.0";
            string up = m.NetUpMbps.HasValue ? m.NetUpMbps.Value.ToString("0.0", CultureInfo.InvariantCulture) : "0.0";
            parts.Add(single ? $"NET ↓{dn} ↑{up}" : $"NET  ↓{dn} ↑{up} Mbps");
        }

        if (s.ShowClockInOverlay)
        {
            string timeText = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            parts.Add(single ? timeText : $"TIME {timeText}");
        }

        if ((s.ShowStopwatchInOverlay || stopwatchRunning) && (s.ShowStopwatchInOverlay || stopwatchElapsed.TotalMilliseconds > 0))
        {
            string tmr = stopwatchElapsed.TotalHours >= 1
                ? stopwatchElapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
                : stopwatchElapsed.ToString(@"mm\:ss\.f", CultureInfo.InvariantCulture);
            parts.Add(single ? $"TMR {tmr}" : $"TMR  {tmr}");
        }

        if (s.ShowMicMuteInOverlay && m.IsMicMuted)
        {
            parts.Add("MIC MUTED");
        }

        if (parts.Count == 0)
        {
            return string.Empty;
        }

        return single ? string.Join(" | ", parts) : string.Join("\n", parts);
    }

    private static string FormatTemp(float? tempC, bool fahrenheit)
    {
        if (!tempC.HasValue) return fahrenheit ? "--°F" : "--°C";
        float val = fahrenheit ? tempC.Value * 9f / 5f + 32f : tempC.Value;
        return $"{Math.Round(val):0}{(fahrenheit ? "°F" : "°C")}";
    }

    private static string FormatRam(SystemMetrics m, RamDisplayFormat format)
    {
        string gb = m.RamUsedGb.HasValue
            ? $"{m.RamUsedGb.Value.ToString("0.0", CultureInfo.InvariantCulture)}GB"
            : "--GB";
        string pct = m.RamUsagePct.HasValue
            ? $"{Math.Round(m.RamUsagePct.Value):0}%"
            : "--%";

        return format switch
        {
            RamDisplayFormat.Gigabytes => gb,
            RamDisplayFormat.Percentage => pct,
            _ => $"{gb} ({pct})"
        };
    }

    private static void SyncMenuChecks()
    {
        // TrayPopupForm reads live settings on open
    }

    private void SetActivationMode(OverlayActivationMode mode)
    {
        _settings.ActivationMode = mode;
        SaveAndRefresh();
    }

    private void AddCustomGame()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Select Game Executable",
            Filter = "Executable Files (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dlg.ShowDialog() != DialogResult.OK)
        {
            return;
        }

        string exeName = Path.GetFileName(dlg.FileName);
        if (!string.IsNullOrWhiteSpace(exeName) &&
            !_settings.CustomGameExes.Any(x => x.Equals(exeName, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.CustomGameExes.Add(exeName);
            SaveAndRefresh();
        }
    }

    private void OpenSettingsFile()
    {
        _settingsService.Save(_settings);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = $"\"{_settingsService.SettingsFilePath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch errors
        }
    }

    private void ReloadSettings()
    {
        _settings = _settingsService.Load();
        SyncMenuChecks();
        UpdateMetricsAndRender(forceRedraw: true);
    }

    private async Task CheckForUpdatesAsync(bool interactive)
    {
        if (_dashboardForm.IsDisposed || !_dashboardForm.IsHandleCreated) return;
        if (_dashboardForm.InvokeRequired)
        {
            _dashboardForm.BeginInvoke((Action)(() => _ = CheckForUpdatesAsync(interactive)));
            return;
        }
        if (_updateInProgress) return;
        _updateInProgress = true;
        try
        {
        if (string.IsNullOrWhiteSpace(_settings.UpdateManifestUrl))
        {
            if (interactive)
            {
                _dashboardForm.SetUpdateStatus("Set a GitHub repository or release installer URL first.");
            }
            return;
        }

        _dashboardForm.SetUpdateStatus("Checking for updates...");
        UpdateCheckResult check = await UpdateService.CheckForUpdateAsync(_settings.UpdateManifestUrl, _pollCts.Token);

        void ApplyOnUi(Action action)
        {
            if (_dashboardForm.IsHandleCreated)
            {
                _dashboardForm.BeginInvoke(action);
            }
        }

        {
            _dashboardForm.SetUpdateStatus(check.StatusMessage);
            if (!check.UpdateAvailable || string.IsNullOrEmpty(check.DownloadUrl))
            {
                return;
            }

            string verKey = check.LatestVersion?.ToString() ?? check.DownloadUrl;
            if (!interactive && string.Equals(_declinedUpdateVersion, verKey, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string curVer = $"{UpdateService.CurrentVersion.Major}.{UpdateService.CurrentVersion.Minor}.{UpdateService.CurrentVersion.Build}";
            string latVer = check.LatestVersion is not null
                ? $"{check.LatestVersion.Major}.{check.LatestVersion.Minor}.{check.LatestVersion.Build}"
                : "New";

            var yesBtn = new TaskDialogButton("Yes, Install");
            var laterBtn = new TaskDialogButton("Later");
            var page = new TaskDialogPage
            {
                Caption = "HippoLay Update Available",
                Heading = $"HippoLay v{latVer} is available",
                Text = $"There is a new update ready (Installed: v{curVer}).\nWould you like to download and install it now?",
                Icon = TaskDialogIcon.Information,
                Buttons = { yesBtn, laterBtn },
                DefaultButton = yesBtn
            };
            bool shouldInstall = TaskDialog.ShowDialog(_dashboardForm, page) == yesBtn;

            if (!shouldInstall)
            {
                _declinedUpdateVersion = verKey;
                return;
            }

            _dashboardForm.SetUpdateStatus($"Downloading v{latVer}...");
            _dashboardForm.SetUpdateProgress(true, 0, $"Downloading v{latVer}...");
            (bool ok, string msg) = await UpdateService.DownloadAndLaunchSwapAsync(
                check.DownloadUrl,
                () => _dashboardForm.BeginInvoke(ExitThread),
                prog => ApplyOnUi(() =>
                {
                    double rxMb = prog.BytesReceived / (1024.0 * 1024.0);
                    string text = prog.TotalBytes > 0
                        ? $"Downloading v{latVer}... {prog.Percent:0}%  \u00B7  {rxMb:0.0} / {prog.TotalBytes / (1024.0 * 1024.0):0.0} MB ({prog.SpeedMBps:0.0} MB/s)"
                        : $"Downloading v{latVer}... {rxMb:0.0} MB ({prog.SpeedMBps:0.0} MB/s)";
                    _dashboardForm.SetUpdateProgress(true, prog.Percent, text);
                    _dashboardForm.SetUpdateStatus(text);
                }),
                _pollCts.Token, check.Sha256);

            if (!ok)
            {
                _dashboardForm.SetUpdateProgress(false, 0, string.Empty);
                _dashboardForm.SetUpdateStatus(msg);
                MessageBox.Show(_dashboardForm, msg, "HippoLay Update Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        }
        catch (Exception ex)
        {
            AppLogger.Error("CheckForUpdatesAsync", ex);
            if (!_dashboardForm.IsDisposed)
            {
                _dashboardForm.SetUpdateProgress(false, 0, string.Empty);
                _dashboardForm.SetUpdateStatus(ex.Message);
            }
        }
        finally { _updateInProgress = false; }
    }

    private void OpenDashboardSettings()
    {
        _dashboardForm.RestoreAndFocus();
        _dashboardForm.OpenSettings();
        _dashboardForm.UpdateMetrics(_latestMetrics, _settings);
        SyncMenuChecks();
    }

    private void OpenHudPlacementEditor()
    {
        if (_placingHud || _updateInProgress) return;
        _placingHud = true;
        _uiTimer.Stop();
        bool dashboardWasVisible = _dashboardForm.Visible;
        try
        {
            Screen display = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _lastGameScreenDevice)
                ?? _activeGameScreen ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];
            // Keep the original HUD out of the screen capture; prevent game detection from moving it mid-edit.
            _trayPopupForm.Hide();
            _dashboardForm.Hide();
            _overlayForm.Hide();
            _crosshairForm.Hide();
            using var editor = new HudPlacementEditorForm(_overlayForm, _settings, display, _dashboardForm.BuildIngamePreviewText());
            if (editor.ShowDialog() == DialogResult.OK)
            {
                _settings.UseCustomHudPosition = true;
                _settings.HudOffsetX = editor.PositionOffset.X;
                _settings.HudOffsetY = editor.PositionOffset.Y;
                // A dashboard can take foreground focus while the game is still presenting.
                // Preserve the edited position for that game's existing profile as well.
                string? profile = !string.IsNullOrEmpty(_activeProfileGame) ? _activeProfileGame : _trackedGameExe;
                if (_settings.PerGameProfilesEnabled && !string.IsNullOrEmpty(profile))
                {
                    if (!_settings.GameProfiles.TryGetValue(profile, out GameOverlayProfile? saved))
                        _settings.GameProfiles[profile] = saved = new GameOverlayProfile
                        { Corner = _settings.Corner, ColorTheme = _settings.ColorTheme, LayoutMode = _settings.LayoutMode };
                    saved.UseCustomHudPosition = true;
                    saved.HudOffsetX = _settings.HudOffsetX;
                    saved.HudOffsetY = _settings.HudOffsetY;
                }
                SaveAndRefresh();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("HUD placement editor", ex);
            MessageBox.Show("Could not open the HUD placement editor: " + ex.Message, "HippoLay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _placingHud = false;
            if (dashboardWasVisible) _dashboardForm.RestoreAndFocus();
            _uiTimer.Start();
            UpdateMetricsAndRender(forceRedraw: true);
        }
    }

    private void ToggleDashboard()
    {
        if (_dashboardForm.Visible && _dashboardForm.WindowState != FormWindowState.Minimized)
        {
            _dashboardForm.Hide();
        }
        else
        {
            _dashboardForm.RestoreAndFocus();
            _dashboardForm.UpdateMetrics(_latestMetrics, _settings);
        }

        SyncMenuChecks();
    }

    private void ToggleVisibility()
    {
        _settings.Visible = !_settings.Visible;
        SaveAndRefresh();
    }

    private void ToggleGreenWhite()
    {
        if (_settings.ColorTheme == OverlayColorTheme.CleanWhite)
        {
            _settings.ColorTheme = _settings.LastAccentTheme == OverlayColorTheme.CleanWhite
                ? OverlayColorTheme.SteamGreen
                : _settings.LastAccentTheme;
        }
        else
        {
            _settings.LastAccentTheme = _settings.ColorTheme;
            _settings.ColorTheme = OverlayColorTheme.CleanWhite;
        }

        SaveAndRefresh();
    }

    private void CycleCorner()
    {
        _settings.UseCustomHudPosition = false;
        _settings.Corner = _settings.Corner switch
        {
            OverlayCorner.TopLeft => OverlayCorner.TopRight,
            OverlayCorner.TopRight => OverlayCorner.BottomRight,
            OverlayCorner.BottomRight => OverlayCorner.BottomLeft,
            _ => OverlayCorner.TopLeft
        };

        SaveAndRefresh();
    }

    private void SetCorner(OverlayCorner corner)
    {
        _settings.Corner = corner;
        _settings.UseCustomHudPosition = false;
        SaveAndRefresh();
    }

    private void SetColorTheme(OverlayColorTheme theme)
    {
        _settings.ColorTheme = theme;
        if (theme != OverlayColorTheme.CleanWhite)
        {
            _settings.LastAccentTheme = theme;
        }

        SaveAndRefresh();
    }

    private void SetLayout(OverlayLayoutMode mode)
    {
        _settings.LayoutMode = mode;
        SaveAndRefresh();
    }

    private void SetRamFormat(RamDisplayFormat format)
    {
        _settings.RamFormat = format;
        SaveAndRefresh();
    }

    private void SetFont(string fontFamily)
    {
        _settings.FontFamily = fontFamily;
        SaveAndRefresh();
    }

    private void ToggleMetric(Action<OverlaySettings> mutate)
    {
        mutate(_settings);
        SaveAndRefresh();
    }

    private void ToggleStartup()
    {
        bool currentlyEnabled = StartupService.IsEnabled();
        StartupService.SetEnabled(!currentlyEnabled);
        SyncMenuChecks();
    }

    private void SaveAndRefresh()
    {
        if (_settings.PerGameProfilesEnabled && !string.IsNullOrWhiteSpace(_activeProfileGame))
        {
            _settings.GameProfiles[_activeProfileGame] = new GameOverlayProfile
            {
                Corner = _settings.Corner,
                UseCustomHudPosition = _settings.UseCustomHudPosition,
                HudOffsetX = _settings.HudOffsetX,
                HudOffsetY = _settings.HudOffsetY,
                ColorTheme = _settings.ColorTheme,
                LayoutMode = _settings.LayoutMode
            };
        }
        _uiTimer.Interval = Math.Clamp(_settings.RefreshIntervalMs, 250, 5000);
        _overlayForm.ApplyHotkeyBindings(_settings);
        _settingsService.Save(_settings);
        RefreshDynamicAppIcons();
        SyncMenuChecks();
        UpdateMetricsAndRender(forceRedraw: true);
    }

    private void RefreshDynamicAppIcons()
    {
        Icon oldIcon = _dynamicAppIcon;
        Icon newIcon = CreateThemedHippoIcon(_settings.ResolveDashboardPalette());
        _dynamicAppIcon = newIcon;
        _trayIcon.Icon = newIcon;
        _dashboardForm.SetWindowIcon(newIcon);
        oldIcon.Dispose();
    }

    private static Icon CreateThemedHippoIcon(DashboardPalette palette)
    {
        using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            var hex = new PointF[]
            {
                new(16f, 1.5f),
                new(29.5f, 8.5f),
                new(29.5f, 23.5f),
                new(16f, 30.5f),
                new(2.5f, 23.5f),
                new(2.5f, 8.5f)
            };

            using var bg = new SolidBrush(Color.FromArgb(245, 16, 20, 28));
            using var border = new Pen(palette.Primary, 2.2f);
            g.FillPolygon(bg, hex);
            g.DrawPolygon(border, hex);

            using var earBrush = new SolidBrush(palette.Primary);
            g.FillEllipse(earBrush, 7f, 7f, 5f, 5f);
            g.FillEllipse(earBrush, 20f, 7f, 5f, 5f);

            using var snout = new SolidBrush(Color.FromArgb(238, 244, 250));
            using var gp = new GraphicsPath();
            gp.AddArc(7f, 11f, 6f, 6f, 180, 90);
            gp.AddArc(19f, 11f, 6f, 6f, 270, 90);
            gp.AddArc(19f, 18f, 6f, 6f, 0, 90);
            gp.AddArc(7f, 18f, 6f, 6f, 90, 90);
            gp.CloseFigure();
            g.FillPath(snout, gp);

            using var visor = new SolidBrush(palette.Secondary);
            g.FillRectangle(visor, 9f, 13f, 14f, 3f);

            using var dot = new SolidBrush(Color.FromArgb(16, 20, 28));
            g.FillEllipse(dot, 10.2f, 18f, 2.8f, 2.8f);
            g.FillEllipse(dot, 19.0f, 18f, 2.8f, 2.8f);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }

    protected override void ExitThreadCore()
    {
        _uiTimer.Stop();
        _uiTimer.Dispose();

        _pollCts.Cancel();
        try
        {
            _hardwarePollTask.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch
        {
            // Ignore cancellation
        }

        _pollCts.Dispose();
        _fpsMonitor.Dispose();
        _hardwareMonitor.Dispose();
        PowerPlanHelper.RestoreOriginal();
        _gameBoost.Dispose();
        _benchmarkLogger.FlushSessionCsv();
        _discordRpc.Dispose();

        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _dynamicAppIcon.Dispose();

        _overlayForm.Close();
        _overlayForm.Dispose();
        _crosshairForm.Close();
        _crosshairForm.Dispose();
        _trayPopupForm.Dispose();
        _dashboardForm.Dispose();

        base.ExitThreadCore();
    }

    private sealed class HardwareSnapshotBox(HardwareSnapshot value)
    {
        public HardwareSnapshot Value { get; } = value;
    }

    private sealed class TrayPopupForm : Form
    {
        private readonly Action _onOpenDashboard;
        private readonly Action _onOpenSettings;
        private readonly Action _onPlaceHud;
        private readonly Action _onToggleOverlay;
        private readonly Action<bool> _onToggleDayMode;
        private readonly Action<OverlayActivationMode> _onSetActivationMode;
        private readonly Action _onToggleStartup;
        private readonly Action _onCaptureScreenshot;
        private readonly Action _onExit;

        private readonly List<(Rectangle Rect, Action OnClick)> _items = new(16);
        private OverlaySettings _settings = new();
        private SystemMetrics _metrics;
        private Point _mousePos = new(-1, -1);

        public TrayPopupForm(
            Action onOpenDashboard,
            Action onOpenSettings,
            Action onPlaceHud,
            Action onToggleOverlay,
            Action<bool> onToggleDayMode,
            Action<OverlayActivationMode> onSetActivationMode,
            Action onToggleStartup,
            Action onCaptureScreenshot,
            Action onExit)
        {
            _onOpenDashboard = onOpenDashboard;
            _onOpenSettings = onOpenSettings;
            _onPlaceHud = onPlaceHud;
            _onToggleOverlay = onToggleOverlay;
            _onToggleDayMode = onToggleDayMode;
            _onSetActivationMode = onSetActivationMode;
            _onToggleStartup = onToggleStartup;
            _onCaptureScreenshot = onCaptureScreenshot;
            _onExit = onExit;

            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(300, 442);
            BackColor = Color.FromArgb(20, 23, 32);
            DoubleBuffered = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.ApplyRoundedWindowCorners(Handle);
        }

        public void ShowNearCursor(OverlaySettings settings, SystemMetrics metrics)
        {
            _settings = settings;
            _metrics = metrics;
            Point pt = Cursor.Position;
            Screen scr = Screen.FromPoint(pt);
            Rectangle wa = scr.WorkingArea;

            int x = Math.Clamp(pt.X - Width / 2, wa.Left + 8, wa.Right - Width - 8);
            int y = pt.Y - Height - 12;
            if (y < wa.Top + 8)
            {
                y = Math.Min(wa.Bottom - Height - 8, pt.Y + 12);
            }

            Location = new Point(x, y);
            Show();
            Activate();
            NativeMethods.SetForegroundWindow(Handle);
            Invalidate();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Hide();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mousePos = e.Location;
            Cursor = _items.Any(it => it.Rect.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (_items[i].Rect.Contains(e.Location))
                {
                    Action cb = _items[i].OnClick;
                    Hide();
                    cb();
                    return;
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            _items.Clear();
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            DashboardPalette palette = _settings.ResolveDashboardPalette();
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);

            using (var bg = new SolidBrush(Color.FromArgb(255, 20, 23, 32)))
            using (var border = new Pen(Color.FromArgb(255, 42, 48, 62), 1f))
            {
                g.FillRectangle(bg, rect);
                g.DrawRectangle(border, rect);
            }

            int x = 14;
            int w = Width - 28;
            int y = 14;

            // Header: HippoLay + status pill
            using (var hFont = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var white = new SolidBrush(Color.White))
            {
                g.DrawString("HippoLay", hFont, white, x + 2, y);
            }
            string statusText = _metrics.IsGameDetected ? "IN GAME" : "READY";
            using (var pillPath = Rounded(new RectangleF(Width - 78, y + 1, 64, 18), 9f))
            using (var pillBg = new SolidBrush(Color.FromArgb(36, _metrics.IsGameDetected ? palette.Primary : Color.FromArgb(140, 154, 174))))
            using (var sFont = new Font("Consolas", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sBrush = new SolidBrush(_metrics.IsGameDetected ? palette.Primary : Color.FromArgb(165, 178, 196)))
            using (var cSf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillPath(pillBg, pillPath);
                g.DrawString(statusText, sFont, sBrush, new RectangleF(Width - 78, y + 1, 64, 18), cSf);
            }
            y += 28;

            // Live Mini Telemetry Strip
            var statsBox = new Rectangle(x, y, w, 42);
            using (var sbPath = Rounded(statsBox, 8f))
            using (var sbBg = new SolidBrush(Color.FromArgb(255, 14, 17, 24)))
            {
                g.FillPath(sbBg, sbPath);
            }

            string fpsS = _metrics.Fps.HasValue ? _metrics.Fps.Value.ToString(CultureInfo.InvariantCulture) : "--";
            string gpuS = _metrics.GpuTempC.HasValue ? $"{Math.Round(_metrics.GpuTempC.Value):0}°" : (_metrics.GpuUsagePct.HasValue ? $"{Math.Round(_metrics.GpuUsagePct.Value):0}%" : "--");
            string cpuS = _metrics.CpuTempC.HasValue ? $"{Math.Round(_metrics.CpuTempC.Value):0}°" : (_metrics.CpuUsagePct.HasValue ? $"{Math.Round(_metrics.CpuUsagePct.Value):0}%" : "--");
            string ramS = _metrics.RamUsagePct.HasValue ? $"{Math.Round(_metrics.RamUsagePct.Value):0}%" : "--";

            int colW = w / 4;
            DrawMiniStat(g, new Rectangle(x, y + 4, colW, 34), "FPS", fpsS, palette.Primary);
            DrawMiniStat(g, new Rectangle(x + colW, y + 4, colW, 34), "GPU", gpuS, palette.Secondary);
            DrawMiniStat(g, new Rectangle(x + colW * 2, y + 4, colW, 34), "CPU", cpuS, Color.White);
            DrawMiniStat(g, new Rectangle(x + colW * 3, y + 4, w - colW * 3, 34), "RAM", ramS, Color.FromArgb(180, 194, 212));
            y += 52;

            DrawMenuRow(g, new Rectangle(x, y, w, 28), "Open HippoLay", "Ctrl+Shift+F12", false, _onOpenDashboard);
            y += 30;
            DrawMenuRow(g, new Rectangle(x, y, w, 28), "Capture Screenshot", "Ctrl+Shift+F8", false, _onCaptureScreenshot);
            y += 30;
            DrawMenuRow(g, new Rectangle(x, y, w, 28), "Settings & Themes", "", false, _onOpenSettings);
            y += 30;
            DrawMenuRow(g, new Rectangle(x, y, w, 28), "Place HUD on screen", "", false, _onPlaceHud);
            y += 34;

            DrawDivider(g, x, y, w);
            y += 10;

            DrawSectionLabel(g, x + 4, y, "APPEARANCE");
            y += 16;
            DrawInlineSegment(g, new Rectangle(x, y, w, 26), palette.Primary,
                ["Dark Mode", "Day Mode"], _settings.IsDayMode ? 1 : 0,
                idx => _onToggleDayMode(idx == 1));
            y += 34;

            DrawSectionLabel(g, x + 4, y, "OVERLAY DETECTION");
            y += 16;
            DrawInlineSegment(g, new Rectangle(x, y, w, 26), palette.Secondary,
                ["Auto", "Strict", "Always"], (int)_settings.ActivationMode,
                idx => _onSetActivationMode((OverlayActivationMode)idx));
            y += 34;

            DrawToggleRow(g, new Rectangle(x, y, w, 28), "In-Game Overlay", _settings.Visible, palette.Primary, _onToggleOverlay);
            y += 30;
            DrawToggleRow(g, new Rectangle(x, y, w, 28), "Start with Windows", StartupService.IsEnabled(), palette.Secondary, _onToggleStartup);
            y += 34;

            DrawDivider(g, x, y, w);
            y += 8;

            DrawMenuRow(g, new Rectangle(x, y, w, 30), "Quit HippoLay", "", true, _onExit);
        }

        private static void DrawMiniStat(Graphics g, Rectangle r, string lbl, string val, Color valColor)
        {
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            using var lFont = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var vFont = new Font("Consolas", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var muted = new SolidBrush(Color.FromArgb(120, 134, 154));
            using var vb = new SolidBrush(valColor);

            g.DrawString(lbl, lFont, muted, new RectangleF(r.Left, r.Top, r.Width, 14), sf);
            g.DrawString(val, vFont, vb, new RectangleF(r.Left, r.Top + 14, r.Width, 18), sf);
        }

        private void DrawMenuRow(Graphics g, Rectangle r, string text, string shortcut, bool danger, Action onClick)
        {
            _items.Add((r, onClick));
            bool hov = r.Contains(_mousePos);
            if (hov)
            {
                using var path = Rounded(r, 6f);
                using var bg = new SolidBrush(danger ? Color.FromArgb(40, 235, 68, 78) : Color.FromArgb(255, 32, 37, 50));
                g.FillPath(bg, path);
            }

            using var font = new Font("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(danger ? Color.FromArgb(255, 130, 138) : (hov ? Color.White : Color.FromArgb(224, 232, 242)));
            using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(text, font, brush, new Rectangle(r.Left + 8, r.Top, r.Width - 16, r.Height), sf);

            if (!string.IsNullOrEmpty(shortcut))
            {
                using var scFont = new Font("Consolas", 10f, FontStyle.Regular, GraphicsUnit.Pixel);
                using var scBrush = new SolidBrush(Color.FromArgb(115, 128, 148));
                using var rSf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(shortcut, scFont, scBrush, new Rectangle(r.Left + 8, r.Top, r.Width - 16, r.Height), rSf);
            }
        }

        private void DrawToggleRow(Graphics g, Rectangle r, string text, bool isOn, Color accent, Action onClick)
        {
            _items.Add((r, onClick));
            bool hov = r.Contains(_mousePos);
            if (hov)
            {
                using var path = Rounded(r, 6f);
                using var bg = new SolidBrush(Color.FromArgb(20, 255, 255, 255));
                g.FillPath(bg, path);
            }

            using var font = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.FromArgb(210, 220, 232));
            using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(text, font, brush, new Rectangle(r.Left + 8, r.Top, r.Width - 52, r.Height), sf);

            int swW = 30;
            int swH = 16;
            int swX = r.Right - swW - 6;
            int swY = r.Top + (r.Height - swH) / 2;
            using var track = Rounded(new RectangleF(swX, swY, swW, swH), 8f);
            using var tBrush = new SolidBrush(isOn ? accent : Color.FromArgb(44, 52, 66));
            g.FillPath(tBrush, track);

            float tx = isOn ? swX + swW - 13 : swX + 3;
            g.FillEllipse(Brushes.White, tx, swY + 3, 10, 10);
        }

        private void DrawInlineSegment(Graphics g, Rectangle r, Color accent, string[] labels, int selected, Action<int> onSelect)
        {
            float w = r.Width / (float)labels.Length;
            using var font = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

            for (int i = 0; i < labels.Length; i++)
            {
                var sr = new Rectangle((int)Math.Round(r.Left + i * w), r.Top, (int)Math.Round(w), r.Height);
                int idx = i;
                _items.Add((sr, () => onSelect(idx)));

                bool sel = i == selected;
                bool hov = sr.Contains(_mousePos);
                if (sel || hov)
                {
                    using var path = Rounded(sr, 5f);
                    using var bg = new SolidBrush(Color.FromArgb(sel ? 34 : 16, 255, 255, 255));
                    g.FillPath(bg, path);
                }

                if (sel)
                {
                    using var pen = new Pen(accent, 2f);
                    g.DrawLine(pen, sr.Left + 8, sr.Bottom - 1, sr.Right - 8, sr.Bottom - 1);
                }

                using var txt = new SolidBrush(sel ? Color.White : Color.FromArgb(145, 158, 175));
                g.DrawString(labels[i], font, txt, sr, sf);
            }
        }

        private static void DrawSectionLabel(Graphics g, int x, int y, string text)
        {
            using var font = new Font("Consolas", 10f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.FromArgb(120, 134, 154));
            g.DrawString(text, font, brush, x, y);
        }

        private static void DrawDivider(Graphics g, int x, int y, int w)
        {
            using var pen = new Pen(Color.FromArgb(26, 255, 255, 255), 1f);
            g.DrawLine(pen, x, y, x + w, y);
        }

        private static GraphicsPath Rounded(RectangleF b, float r)
        {
            float d = r * 2f;
            var p = new GraphicsPath();
            p.AddArc(b.Left, b.Top, d, d, 180, 90);
            p.AddArc(b.Right - d, b.Top, d, d, 270, 90);
            p.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90);
            p.AddArc(b.Left, b.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
