using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using HippoLay.Models;

namespace HippoLay.UI;

/// <summary>
/// HippoLay Studio \u2014 Custom-illustrated hardware &amp; media console for a secondary screen.
/// Features cached custom hardware sprites (GPU card, CPU die, RAM DIMM, Monitor, Vinyl, Gamepad),
/// interactive custom metric buttons, Minimal mode, Spotify per-app mixer, and native Aero Snap.
/// </summary>
public sealed class DashboardForm : Form
{
    private const int HistoryCapacity = 60;
    private static readonly uint WmHippoLayShow = NativeMethods.RegisterWindowMessage("HippoLay_ShowWindow_Msg");

    private readonly Queue<float> _fpsHistory = new(HistoryCapacity);
    private readonly Queue<float> _gpuHistory = new(HistoryCapacity);
    private readonly Queue<float> _cpuHistory = new(HistoryCapacity);
    private readonly List<ClickTarget> _clickTargets = new(64);
    private readonly Stopwatch _sessionClock = Stopwatch.StartNew();

    private SystemMetrics _metrics;
    private OverlaySettings _settings = new();

    private float _smoothedFps;
    private float _smoothedGpuTemp;
    private float _smoothedGpuLoad;
    private float _smoothedCpuLoad;
    private float _targetFps;
    private float _targetGpuTemp;
    private float _targetGpuLoad;
    private float _targetCpuLoad;
    private float _vinylAngle;
    private float _shimmerPhase;
    private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 33 };

    private int _minFps = int.MaxValue;
    private int _maxFps;
    private long _fpsSum;
    private int _fpsSamples;
    private int _onePctLowFps;
    private int _pointOnePctLowFps;

    private int _targetScreenIndex;
    public Rectangle? GameScreenBounds { get; set; }
    private bool _settingsOpen;
    private int _settingsSection; // 0=Appearance, 1=Widgets, 2=In-Game HUD, 3=Game & Perf, 4=Updates
    private bool _themeDropdownOpen;
    private int _settingsScroll;
    private int _settingsMaxScroll;
    private Rectangle _settingsBodyRect;
    private Point _mousePos = new(-1, -1);
    private readonly ToolTip _settingTip = new() { AutoPopDelay = 10000, InitialDelay = 650, ReshowDelay = 150 };
    private readonly List<(Rectangle Bounds, string Text)> _settingTips = [];
    private string _currentSettingDescription = string.Empty;
    private string _lastSettingTip = string.Empty;
    private float _uiScale = 1f;

    private long _lastSpotifyPollMs = -5000;
    private long _copiedFlashUntilMs;
    private long _shotFlashUntilMs;
    private long _cardCopiedFlashUntilMs;
    private long _crosshairCodeFlashUntilMs;
    private string _crosshairFlashText = string.Empty;
    private long _ramCleanedUntilMs;
    private int _ramFreedMb;
    private string _mediaSourceLabel = "MEDIA DECK";
    private string _spotifyTrack = "Media Idle";
    private bool _spotifyRunning;
    private AudioMixerChannel _activeMixerChannel = AudioMixerChannel.Music;
    private float _spotifyVolume = 1f;
    private bool _spotifyMuted;
    private bool _channelHasSession = true;
    private float _sysVolume = 1f;
    private bool _sysMuted;
    private Rectangle _sysVolRect;
    private bool _draggingSpotifyVolume;
    private Rectangle _spotifyVolTrackRect;

    private Services.MatchRecapSnapshot? _activeRecap;
    private bool _recapVisible;
    private bool _stopwatchRunning;
    private TimeSpan _stopwatchElapsed;
    private int _rebindingHotkeySlot = -1;
    private Rectangle _preMiniBarBounds = new(120, 120, 1140, 700);
    private readonly List<(int CardId, Rectangle Bounds)> _cardSlotRects = new(4);
    private int _dragCardId = -1;
    private Point _dragCardStart;
    private bool _isDraggingCard;

    private string _updateStatusText = $"Installed: v{Services.UpdateService.CurrentVersion.Major}.{Services.UpdateService.CurrentVersion.Minor}.{Services.UpdateService.CurrentVersion.Build}  |  Latest: Not checked";
    private bool _isUpdating;
    private double _updatePercent;
    private string _updateProgressText = string.Empty;

    // Cached static background + custom hardware artwork sprites (rebuilt only on theme/size change)
    private Bitmap? _cachedBg;
    private Size _cachedBgSize;
    private string _cachedBgKey = string.Empty;

    private string _cachedSpriteKey = string.Empty;
    private Bitmap? _sprMonitor;
    private Bitmap? _sprGpu;
    private Bitmap? _sprCpu;
    private Bitmap? _sprRam;
    private Bitmap? _sprVinyl;
    private Bitmap? _sprGamepad;

    public event Action? SettingsChanged;
    public event Action? HudDesignerRequested;
    public event Action? PlaceHudRequested;
    public event Action? AddCustomGameRequested;
    public event Action? CheckForUpdatesRequested;
    public event Action? CaptureScreenshotRequested;
    public event Action? ToggleMicMuteRequested;
    public event Action? ToggleStopwatchRequested;
    public event Action? ResetStopwatchRequested;
    public event Action? ExitRequested;

    public void ShowMatchRecap(Services.MatchRecapSnapshot recap)
    {
        _activeRecap = recap;
        _recapVisible = true;
        if (Visible) Invalidate();
    }

    public void SetStopwatchState(bool running, TimeSpan elapsed)
    {
        _stopwatchRunning = running;
        _stopwatchElapsed = elapsed;
    }

    public void NotifyScreenshotSaved()
    {
        _shotFlashUntilMs = Environment.TickCount64 + 1800;
        if (Visible) Invalidate();
    }

    public bool ShowWelcomeOnFirstRun { get; set; }

    private void ShowWelcomeGuide()
    {
        var result = MessageBox.Show(this,
            "Welcome to HippoLay!\n\nWould you like a quick tour? You can skip it and explore on your own.",
            "Welcome to HippoLay", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (result != DialogResult.Yes) return;
        MessageBox.Show(this,
            "Dashboard shows your PC and game performance.\n\nHUD lets you choose what appears over games and position it on screen.\n\nSettings lets you change dashboard cards, themes and game detection. PC Activity shows apps using CPU and memory.\n\nOpen the tray icon to show HippoLay again after closing its window.",
            "HippoLay quick tour", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public DashboardForm()
    {
        Text = "HippoLay";
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(420, 520);
        Size = new Size(1240, 760);
        BackColor = Color.FromArgb(10, 12, 18);
        DoubleBuffered = true;
        ShowInTaskbar = true;
        KeyPreview = true;

        SetStyle(ControlStyles.AllPaintingInWmPaint
               | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer
               | ControlStyles.ResizeRedraw, true);

        _animTimer.Tick += (_, _) => StepAnimations();
        PositionOnPreferredScreen(maximizeIfSecondary: false);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        string curVer = $"v{Services.UpdateService.CurrentVersion.Major}.{Services.UpdateService.CurrentVersion.Minor}.{Services.UpdateService.CurrentVersion.Build}";
        bool updated = !string.Equals(_settings.LastSeenVersion, curVer, StringComparison.OrdinalIgnoreCase);
        _settings.LastSeenVersion = curVer;
        if (updated) SettingsChanged?.Invoke();
        if (ShowWelcomeOnFirstRun)
            BeginInvoke(ShowWelcomeGuide);
        else if (updated)
            BeginInvoke(() => ShowPatchNotesDialog(isPostUpdate: true));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyRoundedWindowCorners(Handle);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.Style |= NativeMethods.WS_THICKFRAME | NativeMethods.WS_MINIMIZEBOX | NativeMethods.WS_MAXIMIZEBOX;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            base.WndProc(ref m);
            if ((int)m.Result == NativeMethods.HTCLIENT)
            {
                Point pt = PointToClient(Cursor.Position);
                const int grip = 6;
                bool left = pt.X < grip;
                bool right = pt.X >= ClientSize.Width - grip;
                bool top = pt.Y < grip;
                bool bottom = pt.Y >= ClientSize.Height - grip;

                if (top && left) m.Result = (IntPtr)NativeMethods.HTTOPLEFT;
                else if (top && right) m.Result = (IntPtr)NativeMethods.HTTOPRIGHT;
                else if (bottom && left) m.Result = (IntPtr)NativeMethods.HTBOTTOMLEFT;
                else if (bottom && right) m.Result = (IntPtr)NativeMethods.HTBOTTOMRIGHT;
                else if (left) m.Result = (IntPtr)NativeMethods.HTLEFT;
                else if (right) m.Result = (IntPtr)NativeMethods.HTRIGHT;
                else if (top) m.Result = (IntPtr)NativeMethods.HTTOP;
                else if (bottom) m.Result = (IntPtr)NativeMethods.HTBOTTOM;
            }
            return;
        }

        if (WmHippoLayShow != 0 && (uint)m.Msg == WmHippoLayShow)
        {
            RestoreAndFocus();
            return;
        }

        base.WndProc(ref m);
    }

    public void RestoreAndFocus()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_RESTORE);
        }

        if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(Bounds)))
        {
            PositionOnPreferredScreen();
        }

        BringToFront();
        Activate();
        NativeMethods.SetForegroundWindow(Handle);
        Invalidate();
    }

    public void SetUpdateStatus(string status)
    {
        _updateStatusText = status;
        if (Visible) Invalidate();
    }

    public void SetUpdateProgress(bool active, double percent, string statusText)
    {
        _isUpdating = active;
        _updatePercent = Math.Clamp(percent, 0, 100);
        _updateProgressText = statusText;
        if (Visible) Invalidate();
    }

    public void SetWindowIcon(Icon icon)
    {
        if (!IsDisposed) Icon = icon;
    }

    public void OpenSettings()
    {
        _settingsOpen = true;
        Invalidate();
    }

    public void PositionOnPreferredScreen(bool maximizeIfSecondary = false)
    {
        Screen[] screens = Screen.AllScreens;
        if (screens.Length == 0) return;

        int secondaryIdx = Array.FindIndex(screens, s => !s.Primary);
        _targetScreenIndex = secondaryIdx >= 0 ? secondaryIdx : 0;
        MoveToScreen(_targetScreenIndex, maximizeIfSecondary);
    }

    public void CycleScreen()
    {
        Screen[] screens = Screen.AllScreens;
        if (screens.Length <= 1) return;

        _targetScreenIndex = (_targetScreenIndex + 1) % screens.Length;
        MoveToScreen(_targetScreenIndex, WindowState == FormWindowState.Maximized);
    }

    private void MoveToScreen(int index, bool maximize)
    {
        Screen[] screens = Screen.AllScreens;
        if (index < 0 || index >= screens.Length) return;

        if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;

        Rectangle wa = screens[index].WorkingArea;
        bool portrait = wa.Height > wa.Width;

        bool ultrawide = wa.Width >= 2.10f * wa.Height;
        int w = portrait
            ? Math.Max(400, (int)(wa.Width * 0.86))
            : ultrawide ? Math.Min(3600, Math.Max(1300, (int)(wa.Width * 0.78)))
            : Math.Min(1140, Math.Max(820, (int)(wa.Width * 0.72)));
        int h = portrait
            ? Math.Min(940, Math.Max(560, (int)(wa.Height * 0.64)))
            : ultrawide ? Math.Min(1080, Math.Max(520, (int)(wa.Height * 0.74)))
            : Math.Min(700, Math.Max(520, (int)(wa.Height * 0.72)));
        w = Math.Min(w, wa.Width);
        h = Math.Min(h, wa.Height);

        Size = new Size(w, h);
        Location = new Point(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2);

        if (maximize) WindowState = FormWindowState.Maximized;
    }

    public void UpdateMetrics(SystemMetrics metrics, OverlaySettings settings)
    {
        _metrics = metrics;
        _settings = settings;

        float rawFps = metrics.Fps ?? 0f;
        float rawGpu = metrics.GpuUsagePct ?? 0f;
        float rawCpu = metrics.CpuUsagePct ?? 0f;

        if (metrics.Fps is > 0 and int liveFps)
        {
            if (liveFps < _minFps) _minFps = liveFps;
            if (liveFps > _maxFps) _maxFps = liveFps;
            _fpsSum += liveFps;
            _fpsSamples++;

            _onePctLowFps = metrics.OnePctLowFps ?? 0;
            _pointOnePctLowFps = metrics.PointOnePctLowFps ?? 0;
        }

        _targetFps = rawFps;
        _targetGpuTemp = metrics.GpuTempC ?? 0f;
        _targetGpuLoad = rawGpu;
        _targetCpuLoad = rawCpu;

        if (!_settings.SmoothAnimationsEnabled)
        {
            _smoothedFps = _targetFps;
            _smoothedGpuTemp = _targetGpuTemp;
            _smoothedGpuLoad = _targetGpuLoad;
            _smoothedCpuLoad = _targetCpuLoad;
            _vinylAngle = 0f;
            if (_animTimer.Enabled) _animTimer.Stop();
        }
        else if (_smoothedFps <= 0.1f && rawFps > 0.1f)
        {
            _smoothedFps = rawFps;
        }

        PushHistory(_fpsHistory, rawFps);
        PushHistory(_gpuHistory, rawGpu);
        PushHistory(_cpuHistory, rawCpu);

        if (Visible && WindowState != FormWindowState.Minimized)
        {
            if (_settings.SmoothAnimationsEnabled && !_animTimer.Enabled) _animTimer.Start();
            Invalidate();
        }
    }

    private bool IsSpotifyActivelyPlaying() =>
        _spotifyRunning &&
        !string.IsNullOrWhiteSpace(_spotifyTrack) &&
        !_spotifyTrack.Equals("Paused", StringComparison.OrdinalIgnoreCase);

    private void StepAnimations()
    {
        if (!Visible || WindowState == FormWindowState.Minimized || !_settings.SmoothAnimationsEnabled)
        {
            _animTimer.Stop();
            return;
        }

        const float ease = 0.28f;
        _smoothedFps += (_targetFps - _smoothedFps) * ease;
        _smoothedGpuTemp += (_targetGpuTemp - _smoothedGpuTemp) * ease;
        _smoothedGpuLoad += (_targetGpuLoad - _smoothedGpuLoad) * ease;
        _smoothedCpuLoad += (_targetCpuLoad - _smoothedCpuLoad) * ease;

        bool spinVinyl = !_settingsOpen && _settings.WidgetSpotifyEnabled && IsSpotifyActivelyPlaying();
        if (spinVinyl)
        {
            _vinylAngle = (_vinylAngle + 2.2f) % 360f;
        }

        if (_isUpdating)
        {
            _shimmerPhase = (_shimmerPhase + 0.045f) % 1.4f;
        }

        bool settled = MathF.Abs(_targetFps - _smoothedFps) < 0.25f
                    && MathF.Abs(_targetGpuTemp - _smoothedGpuTemp) < 0.25f
                    && MathF.Abs(_targetGpuLoad - _smoothedGpuLoad) < 0.25f
                    && MathF.Abs(_targetCpuLoad - _smoothedCpuLoad) < 0.25f
                    && !spinVinyl
                    && !_isUpdating;

        if (settled)
        {
            _smoothedFps = _targetFps;
            _smoothedGpuTemp = _targetGpuTemp;
            _smoothedGpuLoad = _targetGpuLoad;
            _smoothedCpuLoad = _targetCpuLoad;
            _animTimer.Stop();
        }

        Invalidate();
    }

    private static void PushHistory(Queue<float> queue, float value)
    {
        if (queue.Count >= HistoryCapacity) queue.Dequeue();
        queue.Enqueue(value);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        if (_spotifyVolTrackRect.Contains(e.Location) && !_settingsOpen)
        {
            _draggingSpotifyVolume = true;
            UpdateSpotifyVolumeFromMouse(e.X);
            return;
        }

        _mousePos = e.Location;

        for (int i = _clickTargets.Count - 1; i >= 0; i--)
        {
            if (_clickTargets[i].Bounds.Contains(e.Location))
            {
                // Allow drag-to-reorder initiation on main telemetry card shells while preserving click if not dragged
                int cardHit = FindCardIdAt(e.Location);
                if (cardHit >= 0 && !_settingsOpen && !_settings.MiniBarDockMode && _clickTargets[i].Bounds.Height >= 60)
                {
                    _dragCardId = cardHit;
                    _dragCardStart = e.Location;
                    _isDraggingCard = false;
                    return;
                }

                _clickTargets[i].OnClick();
                Invalidate();
                return;
            }
        }

        if (e.Clicks == 2 && e.Y <= 48 && !_settings.MiniBarDockMode)
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            Invalidate();
            return;
        }

        NativeMethods.ReleaseCapture();
        NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, (IntPtr)NativeMethods.HTCAPTION, IntPtr.Zero);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mousePos = e.Location;
        string tip = _settingsOpen ? _settingTips.LastOrDefault(t => t.Bounds.Contains(e.Location)).Text ?? string.Empty : string.Empty;
        if (tip != _lastSettingTip) { _lastSettingTip = tip; _settingTip.SetToolTip(this, tip); }

        if (_dragCardId >= 0 && e.Button == MouseButtons.Left)
        {
            int dx = e.X - _dragCardStart.X;
            int dy = e.Y - _dragCardStart.Y;
            if (_isDraggingCard || (dx * dx + dy * dy) >= 324)
            {
                _isDraggingCard = true;
                Cursor = Cursors.SizeAll;
                Invalidate();
                return;
            }
        }

        if (_draggingSpotifyVolume)
        {
            UpdateSpotifyVolumeFromMouse(e.X);
            return;
        }

        bool overInteractive = (_spotifyVolTrackRect.Contains(e.Location) && !_settingsOpen) ||
                               (_sysVolRect.Contains(e.Location) && !_settingsOpen) ||
                               _clickTargets.Any(t => t.Bounds.Contains(e.Location));

        Cursor = overInteractive ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_settingsOpen && _settingsBodyRect.Contains(e.Location) && _settingsMaxScroll > 0)
        {
            _settingsScroll = Math.Clamp(_settingsScroll - Math.Sign(e.Delta) * 38, 0, _settingsMaxScroll);
            Invalidate();
            return;
        }

        if (!_settingsOpen && _spotifyVolTrackRect.Contains(e.Location))
        {
            _spotifyVolume = Math.Clamp(_spotifyVolume + Math.Sign(e.Delta) * 0.05f, 0f, 1f);
            _spotifyMuted = false;
            SpotifyAudioMixer.SetChannelVolume(_activeMixerChannel, _metrics.ActiveProcessName, _spotifyVolume);
            Invalidate();
            return;
        }

        if (!_settingsOpen && _sysVolRect.Contains(e.Location))
        {
            _sysVolume = Math.Clamp(_sysVolume + Math.Sign(e.Delta) * 0.04f, 0f, 1f);
            _sysMuted = false;
            SpotifyAudioMixer.SetMasterVolume(_sysVolume);
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragCardId >= 0)
        {
            int fromCard = _dragCardId;
            bool wasDrag = _isDraggingCard;
            _dragCardId = -1;
            _isDraggingCard = false;
            Cursor = Cursors.Default;

            if (wasDrag)
            {
                int targetCard = FindCardIdAt(e.Location);
                if (targetCard >= 0 && targetCard != fromCard)
                {
                    SwapCardOrder(fromCard, targetCard);
                }
            }
            else
            {
                // Treat stationary click on card shell as regular click target
                for (int i = _clickTargets.Count - 1; i >= 0; i--)
                {
                    if (_clickTargets[i].Bounds.Contains(e.Location))
                    {
                        _clickTargets[i].OnClick();
                        break;
                    }
                }
            }
        }
        _draggingSpotifyVolume = false;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _mousePos = new Point(-1, -1);
        _draggingSpotifyVolume = false;
        _dragCardId = -1;
        _isDraggingCard = false;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_rebindingHotkeySlot >= 0)
        {
            if (e.KeyCode == Keys.Escape)
            {
                _rebindingHotkeySlot = -1;
                Invalidate();
                e.Handled = true;
                return;
            }

            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
            {
                return;
            }

            int packed = (int)(e.KeyCode | e.Modifiers);
            AssignHotkeySlot(_rebindingHotkeySlot, packed);
            _rebindingHotkeySlot = -1;
            ApplyThemeChange();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        // Keyboard navigation makes long settings pages easier to use.
        if (_settingsOpen && !_themeDropdownOpen && _settingsMaxScroll > 0 &&
            e.Modifiers == Keys.None && e.KeyCode is Keys.PageDown or Keys.PageUp or Keys.Home or Keys.End)
        {
            int page = Math.Max(40, _settingsBodyRect.Height - (int)Px(60));
            _settingsScroll = e.KeyCode switch
            {
                Keys.Home => 0,
                Keys.End => _settingsMaxScroll,
                Keys.PageDown => Math.Min(_settingsMaxScroll, _settingsScroll + page),
                _ => Math.Max(0, _settingsScroll - page)
            };
            Invalidate();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if (e.KeyCode == Keys.Escape)
        {
            if (_themeDropdownOpen) _themeDropdownOpen = false;
            else if (_settingsOpen) _settingsOpen = false;
            else Hide();
            Invalidate();
        }
        else if (e.KeyCode == Keys.F11 && !_settings.MiniBarDockMode)
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _settingTip.Dispose();
            _animTimer.Stop();
            _animTimer.Dispose();
            _cachedBg?.Dispose();
            DisposeSprites();
        }
        base.Dispose(disposing);
    }

    private void DisposeSprites()
    {
        _sprMonitor?.Dispose(); _sprMonitor = null;
        _sprGpu?.Dispose(); _sprGpu = null;
        _sprCpu?.Dispose(); _sprCpu = null;
        _sprRam?.Dispose(); _sprRam = null;
        _sprVinyl?.Dispose(); _sprVinyl = null;
        _sprGamepad?.Dispose(); _sprGamepad = null;
    }

    private float Px(float basePx) => MathF.Round(basePx * _uiScale);

    protected override void OnPaint(PaintEventArgs e)
    {
        _clickTargets.Clear();
        _settingTips.Clear();
        _currentSettingDescription = string.Empty;
        _cardSlotRects.Clear();
        _spotifyVolTrackRect = Rectangle.Empty;
        _sysVolRect = Rectangle.Empty;
        _settingsBodyRect = Rectangle.Empty;

        Rectangle bounds = ClientRectangle;
        bool miniBar = _settings.MiniBarDockMode || bounds.Height <= 90;
        if (bounds.Width < 280 || bounds.Height < (miniBar ? 42 : 280)) return;

        DashboardPalette palette = _settings.ResolveDashboardPalette();
        _uiScale = miniBar
            ? 0.92f
            : Math.Clamp(Math.Min(bounds.Width / 1160f, bounds.Height / 720f), 0.78f, 1.85f);
        PollSpotifyTitleIfNeeded();

        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        EnsureBackgroundCache(bounds.Size, palette);
        EnsureSpriteCache(palette);

        if (_cachedBg is not null) g.DrawImageUnscaled(_cachedBg, 0, 0);

        try
        {
            if (miniBar)
            {
                DrawMiniBarDockView(g, bounds, palette);
                return;
            }

            DrawTopWindowBar(g, bounds, palette);

            bool portrait = bounds.Width < 680 || bounds.Height > bounds.Width * 1.15f;
            int topBarH = (int)Px(50);
            Rectangle mainArea;

            if (portrait)
            {
                // Compact horizontal icon dock at top in Portrait
                DrawPortraitNavDock(g, new Rectangle(14, topBarH, bounds.Width - 28, (int)Px(44)), palette);
                mainArea = new Rectangle(14, topBarH + (int)Px(52), bounds.Width - 28, bounds.Height - topBarH - (int)Px(66));
            }
            else
            {
                // Sleek Left Studio Icon Rail (scaled with window)
                int railW = (int)Px(76);
                var railRect = new Rectangle(14, topBarH, railW, bounds.Height - topBarH - 14);
                DrawLeftIconRail(g, railRect, palette);
                mainArea = new Rectangle(railRect.Right + 14, topBarH, bounds.Width - railRect.Right - 28, bounds.Height - topBarH - 14);
            }

            if (_settingsOpen)
            {
                DrawSidebarSettings(g, mainArea, palette);
                return;
            }

            DrawStudioView(g, mainArea, palette, portrait);
        }
        catch (Exception ex)
        {
            Services.AppLogger.Error("DashboardForm.OnPaint", ex);
        }
    }

    // =========================================================================
    // CUSTOM CACHED BACKGROUND & HARDWARE ARTWORK SPRITES
    // =========================================================================
    private Color TextMainColor => _settings.IsDayMode ? Color.FromArgb(255, 15, 23, 42) : Color.White;
    private Brush TextMainBrush => _settings.IsDayMode ? _dayTextBrush : Brushes.White;
    private Color TextMutedColor => _settings.IsDayMode ? Color.FromArgb(255, 71, 85, 105) : Color.FromArgb(145, 160, 180);
    private Color CardBorderColor => _settings.IsDayMode ? Color.FromArgb(255, 203, 213, 225) : Color.FromArgb(255, 32, 38, 50);
    private Color GlassSurface(int darkAlpha, int lightAlpha = 0) =>
        _settings.IsDayMode
            ? Color.FromArgb(lightAlpha > 0 ? lightAlpha : darkAlpha, 15, 23, 42)
            : Color.FromArgb(darkAlpha, 255, 255, 255);
    private static readonly SolidBrush _dayTextBrush = new(Color.FromArgb(255, 15, 23, 42));

    private void EnsureBackgroundCache(Size size, DashboardPalette palette)
    {
        string key = $"{size.Width}x{size.Height}|{_settings.IsDayMode}|{palette.Primary.ToArgb()}|{palette.Secondary.ToArgb()}|{palette.BgTop.ToArgb()}|{palette.BgBottom.ToArgb()}";
        if (_cachedBg is not null && _cachedBgSize == size && _cachedBgKey == key) return;

        _cachedBg?.Dispose();
        _cachedBgSize = size;
        _cachedBgKey = key;

        var bmp = new Bitmap(size.Width, size.Height);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(0, 0, size.Width, size.Height);
        using (var bgBrush = new LinearGradientBrush(rect, palette.BgTop, palette.BgBottom, LinearGradientMode.Vertical))
        {
            g.FillRectangle(bgBrush, rect);
        }

        // Dual ambient radial washes for depth
        DrawRadialGlow(g, -60, -60, (int)(size.Width * 0.55), (int)(size.Height * 0.55), Color.FromArgb(20, palette.Primary));
        DrawRadialGlow(g, (int)(size.Width * 0.55), (int)(size.Height * 0.45), (int)(size.Width * 0.55), (int)(size.Height * 0.65), Color.FromArgb(14, palette.Secondary));

        using (var border = new Pen(_settings.IsDayMode ? Color.FromArgb(202, 214, 228) : Color.FromArgb(40, 255, 255, 255), 1f))
        {
            g.DrawRectangle(border, 0, 0, size.Width - 1, size.Height - 1);
        }

        _cachedBg = bmp;
    }

    private static void DrawRadialGlow(Graphics g, int x, int y, int w, int h, Color centerColor)
    {
        using var gp = new GraphicsPath();
        gp.AddEllipse(x, y, Math.Max(10, w), Math.Max(10, h));
        using var pgb = new PathGradientBrush(gp)
        {
            CenterColor = centerColor,
            SurroundColors = new[] { Color.Transparent }
        };
        g.FillPath(pgb, gp);
    }

    private void EnsureSpriteCache(DashboardPalette palette)
    {
        string key = $"{palette.Primary.ToArgb()}|{palette.Secondary.ToArgb()}";
        if (_cachedSpriteKey == key && _sprGpu is not null) return;

        DisposeSprites();
        _cachedSpriteKey = key;

        _sprMonitor = RenderMonitorSprite(112, palette.Primary, palette.Secondary);
        _sprGpu = RenderGpuCardSprite(112, palette.Primary, palette.Secondary);
        _sprCpu = RenderCpuDieSprite(112, palette.Secondary, palette.Primary);
        _sprRam = RenderRamDimmSprite(112, palette.Primary, palette.Secondary);
        _sprVinyl = RenderSpotifyVinylSprite(116, Color.FromArgb(255, 0x1D, 0xB9, 0x54));
        _sprGamepad = RenderGamepadSprite(100, palette.Primary, palette.Secondary);
    }

    private static Bitmap RenderMonitorSprite(int sz, Color primary, Color secondary)
    {
        var bmp = new Bitmap(sz, sz);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = sz / 56f;
        g.ScaleTransform(s, s);
        sz = 56;

        using var bezel = new SolidBrush(Color.FromArgb(255, 28, 34, 46));
        using var rim = new Pen(Color.FromArgb(140, primary), 1.5f);
        using var screen = new LinearGradientBrush(new Rectangle(6, 9, sz - 12, sz - 24),
            Color.FromArgb(65, primary), Color.FromArgb(18, secondary), LinearGradientMode.ForwardDiagonal);

        using var frame = CreateRoundedRect(new RectangleF(4, 7, sz - 8, sz - 20), 5f);
        g.FillPath(bezel, frame);
        g.DrawPath(rim, frame);
        g.FillRectangle(screen, 8, 11, sz - 16, sz - 28);

        // Mini waveform inside monitor
        using var wavePen = new Pen(primary, 1.8f);
        g.DrawLines(wavePen, new PointF[]
        {
            new(10, sz - 24), new(18, sz - 26), new(24, 18), new(31, sz - 22), new(39, 16), new(sz - 10, 22)
        });

        // Stand
        using var stand = new SolidBrush(Color.FromArgb(255, 58, 68, 86));
        g.FillRectangle(stand, sz / 2f - 4, sz - 13, 8, 5);
        g.FillRectangle(stand, sz / 2f - 12, sz - 8, 24, 3);
        return bmp;
    }

    private static Bitmap RenderGpuCardSprite(int sz, Color primary, Color secondary)
    {
        var bmp = new Bitmap(sz, sz);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = sz / 56f;
        g.ScaleTransform(s, s);
        sz = 56;

        // Shroud body
        using var body = new LinearGradientBrush(new Rectangle(3, 12, sz - 6, sz - 22),
            Color.FromArgb(255, 36, 43, 56), Color.FromArgb(255, 20, 24, 34), LinearGradientMode.Vertical);
        using var rim = new Pen(Color.FromArgb(150, primary), 1.4f);
        using var shroud = CreateRoundedRect(new RectangleF(3, 12, sz - 6, sz - 24), 5f);
        g.FillPath(body, shroud);
        g.DrawPath(rim, shroud);

        // Top RGB accent bar
        using var rgb = new SolidBrush(primary);
        g.FillRectangle(rgb, 8, 12, sz - 20, 2.5f);

        // Dual cooling fans
        float r = 10.5f;
        float cy = sz / 2f + 1f;
        foreach (float cx in new[] { 17f, sz - 17f })
        {
            using var fanWell = new SolidBrush(Color.FromArgb(255, 13, 16, 22));
            using var fanRing = new Pen(Color.FromArgb(120, secondary), 1.2f);
            g.FillEllipse(fanWell, cx - r, cy - r, r * 2, r * 2);
            g.DrawEllipse(fanRing, cx - r, cy - r, r * 2, r * 2);

            // Fan blades
            using var bladePen = new Pen(Color.FromArgb(165, 200, 215, 235), 1.4f);
            for (int a = 0; a < 360; a += 60)
            {
                double rad = a * Math.PI / 180.0;
                g.DrawLine(bladePen, cx, cy, cx + (float)Math.Cos(rad) * (r - 2f), cy + (float)Math.Sin(rad) * (r - 2f));
            }
            g.FillEllipse(rgb, cx - 2.5f, cy - 2.5f, 5f, 5f);
        }

        // Gold PCIe fingers
        using var gold = new SolidBrush(Color.FromArgb(255, 228, 178, 62));
        g.FillRectangle(gold, 10, sz - 12, sz - 22, 3f);
        return bmp;
    }

    private static Bitmap RenderCpuDieSprite(int sz, Color primary, Color secondary)
    {
        var bmp = new Bitmap(sz, sz);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = sz / 56f;
        g.ScaleTransform(s, s);
        sz = 56;

        // PCB substrate
        using var pcb = new SolidBrush(Color.FromArgb(255, 20, 56, 46));
        using var pcbRim = new Pen(Color.FromArgb(140, primary), 1.3f);
        using var pcbRect = CreateRoundedRect(new RectangleF(6, 6, sz - 12, sz - 12), 4f);
        g.FillPath(pcb, pcbRect);
        g.DrawPath(pcbRim, pcbRect);

        // Brushed IHS metal lid
        using var ihs = new LinearGradientBrush(new Rectangle(12, 12, sz - 24, sz - 24),
            Color.FromArgb(255, 190, 202, 218), Color.FromArgb(255, 110, 122, 140), LinearGradientMode.ForwardDiagonal);
        using var ihsRect = CreateRoundedRect(new RectangleF(13, 13, sz - 26, sz - 26), 3f);
        g.FillPath(ihs, ihsRect);

        // Inner core accent square
        using var coreBrush = new SolidBrush(Color.FromArgb(190, primary));
        g.FillRectangle(coreBrush, sz / 2f - 6, sz / 2f - 6, 12, 12);

        // Gold corner pin-1 triangle
        using var gold = new SolidBrush(Color.FromArgb(255, 240, 190, 65));
        g.FillPolygon(gold, new PointF[] { new(9, sz - 9), new(16, sz - 9), new(9, sz - 16) });
        return bmp;
    }

    private static Bitmap RenderRamDimmSprite(int sz, Color primary, Color secondary)
    {
        var bmp = new Bitmap(sz, sz);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = sz / 56f;
        g.ScaleTransform(s, s);
        sz = 56;

        // Two angled/stacked DIMM sticks
        for (int i = 0; i < 2; i++)
        {
            float y = 12 + i * 18;
            using var stick = CreateRoundedRect(new RectangleF(5, y, sz - 10, 13), 2.5f);
            using var body = new SolidBrush(Color.FromArgb(255, 28, 34, 46));
            using var rim = new Pen(Color.FromArgb(130, i == 0 ? primary : secondary), 1.2f);
            g.FillPath(body, stick);
            g.DrawPath(rim, stick);

            // Top RGB diffuser strip
            using var glow = new SolidBrush(i == 0 ? primary : secondary);
            g.FillRectangle(glow, 8, y + 1.5f, sz - 16, 2.5f);

            // Gold pins
            using var gold = new SolidBrush(Color.FromArgb(255, 228, 178, 62));
            g.FillRectangle(gold, 9, y + 11f, sz - 18, 2f);
        }
        return bmp;
    }

    private static Bitmap RenderSpotifyVinylSprite(int sz, Color spotifyGreen)
    {
        var bmp = new Bitmap(sz, sz);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = sz / 58f;
        g.ScaleTransform(s, s);
        sz = 58;

        float pad = 3f;
        float d = sz - pad * 2;
        using var disc = new LinearGradientBrush(new RectangleF(pad, pad, d, d),
            Color.FromArgb(255, 34, 38, 46), Color.FromArgb(255, 14, 16, 20), LinearGradientMode.ForwardDiagonal);
        g.FillEllipse(disc, pad, pad, d, d);

        using var groove = new Pen(Color.FromArgb(45, 255, 255, 255), 1f);
        g.DrawEllipse(groove, pad + 5, pad + 5, d - 10, d - 10);
        g.DrawEllipse(groove, pad + 10, pad + 10, d - 20, d - 20);

        float cx = sz / 2f;
        using var lbl = new SolidBrush(spotifyGreen);
        g.FillEllipse(lbl, cx - 9, cx - 9, 18, 18);
        using var hole = new SolidBrush(Color.FromArgb(255, 12, 14, 18));
        g.FillEllipse(hole, cx - 3, cx - 3, 6, 6);
        return bmp;
    }

    private static Bitmap RenderGamepadSprite(int sz, Color primary, Color secondary)
    {
        var bmp = new Bitmap(sz, sz);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = sz / 50f;
        g.ScaleTransform(s, s);
        sz = 50;

        using var body = new SolidBrush(Color.FromArgb(255, 32, 38, 50));
        using var rim = new Pen(Color.FromArgb(140, primary), 1.4f);
        using var pill = CreateRoundedRect(new RectangleF(5, 12, sz - 10, sz - 24), 11f);
        g.FillPath(body, pill);
        g.DrawPath(rim, pill);

        // D-pad + ABXY dots
        using var dp = new SolidBrush(Color.FromArgb(200, 215, 228, 242));
        g.FillRectangle(dp, 13, sz / 2f - 4, 3, 8);
        g.FillRectangle(dp, 10.5f, sz / 2f - 1.5f, 8, 3);

        using var b1 = new SolidBrush(primary);
        using var b2 = new SolidBrush(secondary);
        g.FillEllipse(b1, sz - 18, sz / 2f - 5, 4.5f, 4.5f);
        g.FillEllipse(b2, sz - 13, sz / 2f, 4.5f, 4.5f);
        return bmp;
    }

    // =========================================================================
    // TOP WINDOW BAR + LEFT NAVIGATION RAIL
    // =========================================================================
    private void DrawTopWindowBar(Graphics g, Rectangle bounds, DashboardPalette palette)
    {
        using var divider = new Pen(GlassSurface(22, 24), 1f);
        g.DrawLine(divider, 14, (int)Px(46), bounds.Width - 14, (int)Px(46));
        float logoSz = Px(24);
        DrawHippoLogo(g, new RectangleF(18, 11, logoSz, logoSz), palette);

        using var brandFont = new Font("Segoe UI", Px(16f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var subFont = new Font("Segoe UI", Px(11.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var whiteBrush = new SolidBrush(TextMainColor);

        float brandX = 24 + logoSz;
        g.DrawString("HippoLay", brandFont, whiteBrush, brandX, 13, StringFormat.GenericTypographic);
        if (bounds.Width >= 1050 && !_isUpdating)
        {
            string ver = $"v{Services.UpdateService.CurrentVersion.Major}.{Services.UpdateService.CurrentVersion.Minor}.{Services.UpdateService.CurrentVersion.Build}";
            string tag = _metrics.IsGameDetected ? $"{ver}  \u25CF  GAME ACTIVE" : $"{ver}  \u00B7  DASHBOARD";
            using var tagBrush = new SolidBrush(_metrics.IsGameDetected ? palette.Primary : Color.FromArgb(145, 160, 180));
            float tagX = brandX + Px(82);
            g.DrawString(tag, subFont, tagBrush, tagX, 16, StringFormat.GenericTypographic);
        }

        if (_isUpdating && bounds.Width >= 1180 && !(_settingsOpen && _settingsSection == 4))
        {
            int barW = Math.Clamp(bounds.Width - 640, 180, 340);
            int barX = (bounds.Width - barW) / 2 + 20;
            DrawUpdateProgressBar(g, new Rectangle(barX, 8, barW, 30), palette, compact: true);
        }

        int y = 10;
        int h = 26;
        int right = bounds.Width - 12;

        var closeRect = new Rectangle(right - 28, y, 28, h);
        var maxRect = new Rectangle(closeRect.Left - 28, y, 26, h);
        var minRect = new Rectangle(maxRect.Left - 28, y, 26, h);
        var pinRect = new Rectangle(minRect.Left - 42, y, 38, h);

        if (bounds.Width >= 750 && !_isUpdating)
        {
            var resetRect = new Rectangle(pinRect.Left - 52, y, 48, h);
            DrawActionLink(g, resetRect, "Reset", palette.Secondary, false, ResetSessionStats);

            bool copied = Environment.TickCount64 < _copiedFlashUntilMs;
            var copyRect = new Rectangle(resetRect.Left - 56, y, 52, h);
            DrawActionLink(g, copyRect, copied ? "Copied" : "Copy", palette.Primary, copied, CopyTelemetrySnapshot);

            bool shotSaved = Environment.TickCount64 < _shotFlashUntilMs;
            var shotRect = new Rectangle(copyRect.Left - 52, y, 48, h);
            DrawActionLink(g, shotRect, shotSaved ? "Saved" : "Shot", palette.Secondary, shotSaved, () => CaptureScreenshotRequested?.Invoke());

            var barRect = new Rectangle(shotRect.Left - 46, y, 42, h);
            DrawActionLink(g, barRect, "Bar", palette.Secondary, _settings.MiniBarDockMode, ToggleMiniBarDockMode);

            var modeRect = new Rectangle(barRect.Left - 48, y, 44, h);
            DrawActionLink(g, modeRect, _settings.IsDayMode ? "Day" : "Dark", palette.Secondary, _settings.IsDayMode, () =>
            {
                _settings.IsDayMode = !_settings.IsDayMode;
                ApplyThemeChange();
            });

            if (bounds.Width >= 900)
            {
                bool cardSaved = Environment.TickCount64 < _cardCopiedFlashUntilMs;
                var cardRect = new Rectangle(modeRect.Left - 62, y, 58, h);
                DrawActionLink(g, cardRect, cardSaved ? "PNG!" : "Card", palette.Primary, cardSaved, ExportBenchmarkCardToClipboard);

                if (_activeRecap is not null && !_recapVisible && bounds.Width >= 1180)
                {
                    var recapRect = new Rectangle(cardRect.Left - 60, y, 56, h);
                    DrawActionLink(g, recapRect, "Recap", palette.Secondary, false, () => { _recapVisible = true; Invalidate(); });
                }
            }
        }

        DrawActionLink(g, pinRect, "Pin", palette.Primary, TopMost, () =>
        {
            TopMost = !TopMost;
            Invalidate();
        });

        DrawWindowGlyph(g, minRect, "min", TextMutedColor, false, () => WindowState = FormWindowState.Minimized);
        DrawWindowGlyph(g, maxRect, WindowState == FormWindowState.Maximized ? "restore" : "max", TextMutedColor, false, () =>
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            Invalidate();
        });
        DrawWindowGlyph(g, closeRect, "close", Color.FromArgb(230, 88, 94), true, Hide);
    }

    private void DrawLeftIconRail(Graphics g, Rectangle rail, DashboardPalette palette)
    {
        DrawCardSurface(g, rail, palette.CardBg, Color.FromArgb(28, 34, 46));

        int bw = rail.Width - 12;
        int bx = rail.Left + 6;
        int y = rail.Top + 10;

        DrawRailIconButton(g, new Rectangle(bx, y, bw, 50), "Dashboard", palette.Primary,
            !_settingsOpen,
            (gr, r, col) => DrawGridIcon(gr, r, col),
            () => { _settingsOpen = false; _settings.DashboardView = DashboardViewMode.Bento; ApplyThemeChange(); });
        y += 56;

        DrawRailIconButton(g, new Rectangle(bx, y, bw, 50), "HUD", palette.Primary,
            _settingsOpen && _settingsSection == 2,
            (gr, r, col) => DrawHudLayersIcon(gr, r, col),
            () => { _settingsOpen = true; _settingsSection = 2; _themeDropdownOpen = false; Invalidate(); });
        y += 56;

        DrawRailIconButton(g, new Rectangle(bx, y, bw, 50), "Settings", palette.Primary,
            _settingsOpen && _settingsSection != 2,
            (gr, r, col) => DrawSlidersIcon(gr, r, col),
            () => { _settingsOpen = true; if (_settingsSection == 2) _settingsSection = 0; _themeDropdownOpen = false; Invalidate(); });


    }

    private void DrawPortraitNavDock(Graphics g, Rectangle dock, DashboardPalette palette)
    {
        DrawCardSurface(g, dock, palette.CardBg, Color.FromArgb(28, 34, 46));
        string[] labels = ["Dashboard", "HUD", "Settings"];
        float w = dock.Width / (float)labels.Length;
        for (int i = 0; i < labels.Length; i++)
        {
            var r = new Rectangle((int)Math.Round(dock.Left + i * w), dock.Top + 4, (int)Math.Round(w), dock.Height - 8);
            bool active = i switch
            {
                0 => !_settingsOpen,
                1 => _settingsOpen && _settingsSection == 2,
                2 => _settingsOpen && _settingsSection != 2,
                _ => false
            };

            int idx = i;
            DrawActionLink(g, r, labels[i], palette.Primary, active, () =>
            {
                if (idx == 0) { _settingsOpen = false; _settings.DashboardView = DashboardViewMode.Bento; ApplyThemeChange(); }
                else if (idx == 1) { _settingsOpen = true; _settingsSection = 2; Invalidate(); }
                else if (idx == 2) { _settingsOpen = true; if (_settingsSection == 2) _settingsSection = 0; Invalidate(); }
            });
        }
    }

    private void DrawRailIconButton(
        Graphics g,
        Rectangle rect,
        string label,
        Color accent,
        bool active,
        Action<Graphics, Rectangle, Color> drawIcon,
        Action onClick,
        bool isDanger = false)
    {
        _clickTargets.Add(new ClickTarget(rect, onClick));
        bool hovered = rect.Contains(_mousePos);

        if (active || hovered)
        {
            using var path = CreateRoundedRect(rect, Px(15));
            Color fill = isDanger
                ? Color.FromArgb(40, 235, 68, 78)
                : GlassSurface(active ? 32 : 16, active ? 22 : 10);
            using var bg = new SolidBrush(fill);
            g.FillPath(bg, path);
        }

        Color col = isDanger
            ? (hovered ? Color.FromArgb(255, 130, 138) : Color.FromArgb(215, 92, 100))
            : (active ? accent : (hovered ? TextMainColor : TextMutedColor));

        drawIcon(g, new Rectangle(rect.Left, rect.Top + 6, rect.Width, Math.Max(20, rect.Height - 26)), col);

        using var font = new Font("Segoe UI", Px(11.5f), active ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var txt = new SolidBrush(active || hovered ? TextMainColor : TextMutedColor);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        ResponsiveText.Draw(g, label, font, txt, new RectangleF(rect.Left + Px(2), rect.Bottom - Px(23), rect.Width - Px(4), Px(20)), sf);
    }

    private void ToggleMiniBarDockMode()
    {
        if (!_settings.MiniBarDockMode)
        {
            if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
            _preMiniBarBounds = Bounds;
            _settings.MiniBarDockMode = true;
            _settingsOpen = false;
            MinimumSize = new Size(420, 50);
            Screen scr = Screen.FromControl(this);
            Rectangle wa = scr.WorkingArea;
            int barW = Math.Clamp((int)(wa.Width * 0.84), 680, Math.Max(680, wa.Width - 24));
            Bounds = new Rectangle(wa.Left + (wa.Width - barW) / 2, wa.Top + 8, barW, 56);
        }
        else
        {
            _settings.MiniBarDockMode = false;
            MinimumSize = new Size(420, 520);
            if (_preMiniBarBounds.Width >= 420 && _preMiniBarBounds.Height >= 520)
            {
                Bounds = _preMiniBarBounds;
            }
            else
            {
                Size = new Size(1140, 700);
            }
        }
        ApplyThemeChange();
    }

    private void DrawMiniBarDockView(Graphics g, Rectangle bounds, DashboardPalette palette)
    {
        DrawCardSurface(g, new Rectangle(1, 1, bounds.Width - 2, bounds.Height - 2), palette.CardBg, Color.FromArgb(95, palette.Primary));

        int cy = bounds.Height / 2;
        DrawHippoLogo(g, new RectangleF(12, cy - 11, 22, 22), palette);

        using var lblFont = new Font("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var valFont = new Font("Segoe UI", 14.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var mutedBrush = new SolidBrush(TextMutedColor);
        using var primBrush = new SolidBrush(palette.Primary);
        using var secBrush = new SolidBrush(palette.Secondary);

        int x = 42;
        int rightReserve = 128;

        void DrawPillMetric(string tag, string val, Brush tagBr, Brush valBr, int segW)
        {
            if (x + segW > bounds.Width - rightReserve) return;
            ResponsiveText.Draw(g, tag, lblFont, tagBr, new RectangleF(x, cy - 17, segW - 14, 16));
            ResponsiveText.Draw(g, val, valFont, valBr, new RectangleF(x, cy - 1, segW - 14, 19));
            using var sep = new Pen(GlassSurface(26, 22), 1f);
            g.DrawLine(sep, x + segW - 8, 10, x + segW - 8, bounds.Height - 10);
            x += segW;
        }

        string fpsS = _metrics.Fps.HasValue ? _metrics.Fps.Value.ToString(CultureInfo.InvariantCulture) : "0";
        string lowS = _onePctLowFps > 0 ? $" (1% {_onePctLowFps})" : string.Empty;
        DrawPillMetric("FPS", $"{fpsS}{lowS}", primBrush, TextMainBrush, _onePctLowFps > 0 ? 122 : 76);

        if (x + 86 <= bounds.Width - rightReserve && _fpsHistory.Count >= 3)
        {
            var spRect = new Rectangle(x, 12, 74, bounds.Height - 24);
            float cap = Math.Max(_settings.FpsTargetCap, _smoothedFps > 144 ? 240f : 144f);
            DrawSparkline(g, spRect, _fpsHistory, palette.Primary, cap, fillArea: false);
            x += 86;
        }

        string gpuS = $"{FormatTempDashboard(_metrics.GpuTempC)}  {(_metrics.GpuUsagePct.HasValue ? $"{Math.Round(_metrics.GpuUsagePct.Value):0}%" : "--%")}";
        DrawPillMetric("GPU", gpuS, primBrush, TextMainBrush, 108);

        string cpuS = $"{FormatTempDashboard(_metrics.CpuTempC)}  {(_metrics.CpuUsagePct.HasValue ? $"{Math.Round(_metrics.CpuUsagePct.Value):0}%" : "--%")}";
        DrawPillMetric("CPU", cpuS, secBrush, TextMainBrush, 108);

        if (_metrics.RamUsedGb.HasValue)
        {
            DrawPillMetric("RAM", $"{_metrics.RamUsedGb.Value.ToString("0.0", CultureInfo.InvariantCulture)} GB", mutedBrush, TextMainBrush, 86);
        }

        if (x + 74 <= bounds.Width - rightReserve)
        {
            var micR = new Rectangle(x, cy - 12, 66, 24);
            DrawActionLink(g, micR, _metrics.IsMicMuted ? "Mic Off" : "Mic On",
                _metrics.IsMicMuted ? Color.FromArgb(245, 88, 96) : palette.Primary,
                _metrics.IsMicMuted, () => ToggleMicMuteRequested?.Invoke());
            x += 74;
        }

        if (x + 170 <= bounds.Width - rightReserve)
        {
            DrawVectorIconButton(g, new Rectangle(x, cy - 11, 24, 22), palette.Primary, false, DrawPrevIcon, () => SendMediaKey(NativeMethods.VK_MEDIA_PREV_TRACK));
            DrawVectorIconButton(g, new Rectangle(x + 26, cy - 11, 24, 22), Color.FromArgb(0x1D, 0xB9, 0x54), true, DrawPlayPauseIcon, () => SendMediaKey(NativeMethods.VK_MEDIA_PLAY_PAUSE));
            DrawVectorIconButton(g, new Rectangle(x + 52, cy - 11, 24, 22), palette.Primary, false, DrawNextIcon, () => SendMediaKey(NativeMethods.VK_MEDIA_NEXT_TRACK));
            int availTrackW = (bounds.Width - rightReserve) - (x + 82);
            if (availTrackW >= 60)
            {
                using var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
                ResponsiveText.Draw(g, _spotifyTrack, lblFont, _spotifyRunning ? TextMainBrush : mutedBrush, new RectangleF(x + 82, 6, availTrackW, bounds.Height - 12), sf);
            }
        }

        var closeRect = new Rectangle(bounds.Width - 34, cy - 13, 26, 26);
        var expRect = new Rectangle(closeRect.Left - 62, cy - 13, 56, 26);
        var pinRect = new Rectangle(expRect.Left - 42, cy - 13, 38, 26);
        DrawActionLink(g, pinRect, "Pin", palette.Primary, TopMost, () => { TopMost = !TopMost; Invalidate(); });
        DrawActionLink(g, expRect, "Full", palette.Secondary, false, ToggleMiniBarDockMode);
        DrawWindowGlyph(g, closeRect, "close", Color.FromArgb(230, 88, 94), true, Hide);
    }

    private void EnsureValidCardOrder()
    {
        if (_settings.DashboardCardOrder is null || _settings.DashboardCardOrder.Count != 4 ||
            !_settings.DashboardCardOrder.Contains(0) || !_settings.DashboardCardOrder.Contains(1) ||
            !_settings.DashboardCardOrder.Contains(2) || !_settings.DashboardCardOrder.Contains(3))
        {
            _settings.DashboardCardOrder = [0, 1, 2, 3];
        }
    }

    private int FindCardIdAt(Point pt)
    {
        for (int i = 0; i < _cardSlotRects.Count; i++)
        {
            if (_cardSlotRects[i].Bounds.Contains(pt)) return _cardSlotRects[i].CardId;
        }
        return -1;
    }

    private void SwapCardOrder(int cardA, int cardB)
    {
        EnsureValidCardOrder();
        int idxA = _settings.DashboardCardOrder.IndexOf(cardA);
        int idxB = _settings.DashboardCardOrder.IndexOf(cardB);
        if (idxA >= 0 && idxB >= 0 && idxA != idxB)
        {
            (_settings.DashboardCardOrder[idxA], _settings.DashboardCardOrder[idxB]) =
                (_settings.DashboardCardOrder[idxB], _settings.DashboardCardOrder[idxA]);
            ApplyThemeChange();
        }
    }

    private bool IsMainCardEnabled(int cardId) => cardId switch
    {
        0 => _settings.DashboardShowFpsCard,
        1 => _settings.DashboardShowGpuCard,
        2 => _settings.DashboardShowCpuCard,
        3 => _settings.DashboardShowRamCard,
        _ => false
    };

    private void DrawMainCardById(Graphics g, int cardId, Rectangle rect, DashboardPalette palette)
    {
        _cardSlotRects.Add((cardId, rect));
        switch (cardId)
        {
            case 0: DrawStudioFpsButton(g, rect, palette); break;
            case 1: DrawStudioGpuButton(g, rect, palette); break;
            case 2: DrawStudioCpuButton(g, rect, palette); break;
            case 3: DrawStudioRamButton(g, rect, palette); break;
        }

        if (_isDraggingCard && _dragCardId >= 0)
        {
            bool isSource = _dragCardId == cardId;
            bool isDropTarget = !isSource && rect.Contains(_mousePos);
            if (isSource || isDropTarget)
            {
                using var hlPen = new Pen(isDropTarget ? palette.Secondary : Color.FromArgb(140, palette.Primary), isDropTarget ? 2.2f : 1.4f);
                if (isSource) hlPen.DashStyle = DashStyle.Dash;
                g.DrawRectangle(hlPen, rect.Left + 1, rect.Top + 1, rect.Width - 3, rect.Height - 3);
            }
        }
    }

    private void DrawMatchRecapBanner(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        if (_activeRecap is null) return;
        var r = _activeRecap;
        DrawCardSurface(g, rect, palette.CardBg, Color.FromArgb(140, palette.Primary));

        using var tagFont = new Font("Segoe UI", Px(10.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var mainFont = new Font("Segoe UI", Px(12.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var primBrush = new SolidBrush(palette.Primary);
        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        string delta = string.Empty;
        if (r.PrevSessionAvgFps is > 0 and int prev)
        {
            int d = r.AvgFps - prev;
            delta = d >= 0 ? $" (+{d} vs prev)" : $" ({d} vs prev)";
        }

        string gpuS = r.PeakGpuTempC.HasValue ? $" \u00B7 GPU {Math.Round(r.PeakGpuTempC.Value):0}\u00B0C" : string.Empty;
        string cpuS = r.PeakCpuTempC.HasValue ? $" \u00B7 CPU {Math.Round(r.PeakCpuTempC.Value):0}\u00B0C" : string.Empty;
        string summary = $"{r.GameName} ({r.Duration:mm\\:ss})  \u2014  AVG {r.AvgFps} FPS{delta}  \u00B7  1% {r.OnePctLow}  \u00B7  0.1% {r.PointOnePctLow}{gpuS}{cpuS}";

        int btnX = rect.Right - 34;
        DrawWindowGlyph(g, new Rectangle(btnX, rect.Top + (rect.Height - 24) / 2, 24, 24), "close", TextMutedColor, false, () =>
        {
            _recapVisible = false;
            Invalidate();
        });

        int shareW = 84;
        var shareRect = new Rectangle(btnX - shareW - 8, rect.Top + (rect.Height - 26) / 2, shareW, 26);
        bool cardFlash = Environment.TickCount64 < _cardCopiedFlashUntilMs;
        DrawActionLink(g, shareRect, cardFlash ? "Copied!" : "Share PNG", palette.Primary, true, ExportBenchmarkCardToClipboard);

        g.DrawString("MATCH RECAP", tagFont, primBrush, rect.Left + 14, rect.Top + 7);
        ResponsiveText.Draw(g, summary, mainFont, TextMainBrush, new RectangleF(rect.Left + 14, rect.Top + 22, Math.Max(1, shareRect.Left - rect.Left - 24), 20), sf);
    }

    private void ExportBenchmarkCardToClipboard()
    {
        int avg = _fpsSamples > 0 ? (int)Math.Round(_fpsSum / (double)_fpsSamples) : (_metrics.Fps ?? 0);
        string? saved = Services.BenchmarkCardRenderer.RenderAndCopyToClipboard(
            _metrics,
            _activeRecap,
            _fpsHistory.ToArray(),
            avg,
            _onePctLowFps,
            _pointOnePctLowFps,
            _maxFps,
            _sessionClock.Elapsed,
            _settings.ResolveDashboardPalette());
        if (!string.IsNullOrEmpty(saved))
        {
            _cardCopiedFlashUntilMs = Environment.TickCount64 + 1800;
            Services.AudioCueService.PlayScreenshot(_settings.AudioFeedbackEnabled);
            Invalidate();
        }
    }

    // =========================================================================
    // STUDIO VIEW (CUSTOM SPRITES + INTERACTIVE METRIC BUTTONS + SPOTIFY DECK)
    // =========================================================================
    private void DrawStudioView(Graphics g, Rectangle area, DashboardPalette palette, bool portrait)
    {
        const int gap = 12;
        EnsureValidCardOrder();

        var orderedCards = new List<int>(4);
        foreach (int cid in _settings.DashboardCardOrder)
        {
            if (IsMainCardEnabled(cid)) orderedCards.Add(cid);
        }

        int curY = area.Top;
        if (_recapVisible && _activeRecap is not null && area.Height >= 460)
        {
            DrawMatchRecapBanner(g, new Rectangle(area.Left, curY, area.Width, 46), palette);
            curY += 46 + gap;
            area = new Rectangle(area.Left, curY, area.Width, area.Bottom - curY);
        }

        if (portrait)
        {
            int fpsH = Math.Max(144, (int)(area.Height * 0.27));
            int metricH = Math.Max(108, (int)(area.Height * 0.20));
            int spotifyH = 96;
            int y = area.Top;

            if (orderedCards.Count > 0)
            {
                DrawMainCardById(g, orderedCards[0], new Rectangle(area.Left, y, area.Width, fpsH), palette);
                y += fpsH + gap;
            }

            if (orderedCards.Count >= 3)
            {
                int halfW = (area.Width - gap) / 2;
                DrawMainCardById(g, orderedCards[1], new Rectangle(area.Left, y, halfW, metricH), palette);
                DrawMainCardById(g, orderedCards[2], new Rectangle(area.Left + halfW + gap, y, area.Width - halfW - gap, metricH), palette);
                y += metricH + gap;
            }
            else if (orderedCards.Count == 2)
            {
                DrawMainCardById(g, orderedCards[1], new Rectangle(area.Left, y, area.Width, metricH), palette);
                y += metricH + gap;
            }

            if (orderedCards.Count >= 4)
            {
                DrawMainCardById(g, orderedCards[3], new Rectangle(area.Left, y, area.Width, 96), palette);
                y += 96 + gap;
            }

            if (_settings.WidgetSpotifyEnabled && y + spotifyH <= area.Bottom)
            {
                DrawSpotifyDeck(g, new Rectangle(area.Left, y, area.Width, spotifyH), palette);
            }
            return;
        }

        // Wide workspaces use a single row of independently reorderable metric cards.
        // Keep lower widgets in a separate row rather than stretching the FPS hero across
        // a 21:9 or 32:9 screen.
        if (area.Width >= 1260 && area.Width >= area.Height * 2.10f)
        {
            DrawUltrawideView(g, area, palette, orderedCards);
            return;
        }

        // Landscape Dashboard Layout (respects custom drag/reorder DashboardCardOrder):
        bool hasHero = orderedCards.Count > 0;
        int row2Count = Math.Max(0, orderedCards.Count - 1);

        curY = area.Top;
        int row1H = hasHero ? Math.Max(154, (int)(area.Height * (row2Count > 0 ? 0.36 : 0.68))) : 0;
        int row2H = row2Count > 0 ? Math.Max(148, (int)(area.Height * 0.36)) : 0;

        if (hasHero)
        {
            DrawMainCardById(g, orderedCards[0], new Rectangle(area.Left, curY, area.Width, row1H), palette);
            curY += row1H + gap;
        }

        if (row2Count > 0)
        {
            int cardW = (area.Width - gap * (row2Count - 1)) / row2Count;
            for (int i = 0; i < row2Count; i++)
            {
                int cw = i == row2Count - 1 ? area.Right - (area.Left + (cardW + gap) * i) : cardW;
                DrawMainCardById(g, orderedCards[i + 1], new Rectangle(area.Left + (cardW + gap) * i, curY, cw, row2H), palette);
            }
            curY += row2H + gap;
        }

        int row3Y = curY;
        int row3H = area.Bottom - row3Y;

        if (row3H >= 74)
        {
            var bottomWidgets = new List<(int Weight, Action<Rectangle> Draw)>();
            if (_settings.WidgetSpotifyEnabled) bottomWidgets.Add((52, r => DrawSpotifyDeck(g, r, palette)));
            if (_settings.WidgetActiveAppEnabled) bottomWidgets.Add((24, r => DrawTargetWidget(g, r, palette)));
            if (_settings.WidgetClockEnabled) bottomWidgets.Add((23, r => DrawClockWidget(g, r, palette)));
            if (_settings.WidgetNetworkEnabled) bottomWidgets.Add((21, r => DrawNetworkWidget(g, r, palette)));
            if (_settings.WidgetStorageEnabled) bottomWidgets.Add((22, r => DrawStorageWidget(g, r, palette)));

            if (bottomWidgets.Count > 0)
            {
                int totalW = bottomWidgets.Sum(w => w.Weight);
                int usableW = area.Width - gap * (bottomWidgets.Count - 1);
                int cx = area.Left;
                for (int i = 0; i < bottomWidgets.Count; i++)
                {
                    int w = i == bottomWidgets.Count - 1
                        ? area.Right - cx
                        : (int)Math.Round(usableW * (bottomWidgets[i].Weight / (float)totalW));
                    bottomWidgets[i].Draw(new Rectangle(cx, row3Y, w, row3H));
                    cx += w + gap;
                }
            }
        }
    }

    private void DrawUltrawideView(Graphics g, Rectangle area, DashboardPalette palette, List<int> orderedCards)
    {
        int gap = Math.Max(12, (int)Px(12));
        var widgets = new List<(int Weight, Action<Rectangle> Draw)>();
        if (_settings.WidgetSpotifyEnabled) widgets.Add((48, r => DrawSpotifyDeck(g, r, palette)));
        if (_settings.WidgetActiveAppEnabled) widgets.Add((24, r => DrawTargetWidget(g, r, palette)));
        if (_settings.WidgetClockEnabled) widgets.Add((23, r => DrawClockWidget(g, r, palette)));
        if (_settings.WidgetNetworkEnabled) widgets.Add((21, r => DrawNetworkWidget(g, r, palette)));
        if (_settings.WidgetStorageEnabled) widgets.Add((22, r => DrawStorageWidget(g, r, palette)));

        int mainH = orderedCards.Count == 0 ? 0 : widgets.Count == 0
            ? area.Height : Math.Clamp((int)(area.Height * 0.59f), 0, Math.Max(0, area.Height - gap));
        if (orderedCards.Count > 0 && mainH > 0)
        {
            int cellW = (area.Width - gap * (orderedCards.Count - 1)) / orderedCards.Count;
            int x = area.Left;
            for (int i = 0; i < orderedCards.Count; ++i)
            {
                int w = i == orderedCards.Count - 1 ? area.Right - x : cellW;
                DrawMainCardById(g, orderedCards[i], new Rectangle(x, area.Top, w, mainH), palette);
                x += w + gap;
            }
        }

        int widgetY = mainH > 0 ? area.Top + mainH + gap : area.Top;
        int widgetH = area.Bottom - widgetY;
        if (widgets.Count == 0 || widgetH < 74) return;
        int totalWeight = widgets.Sum(w => w.Weight);
        int usableW = area.Width - gap * (widgets.Count - 1);
        int wx = area.Left;
        for (int i = 0; i < widgets.Count; ++i)
        {
            int ww = i == widgets.Count - 1 ? area.Right - wx
                : (int)(usableW * (widgets[i].Weight / (float)totalWeight));
            widgets[i].Draw(new Rectangle(wx, widgetY, ww, widgetH));
            wx += ww + gap;
        }
    }

    private void DrawStudioFpsButton(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        bool hovered = DrawInteractiveCardShell(g, rect, palette.CardBg, palette.Primary, () =>
        {
            // Clicking the FPS button toggles FPS in the in-game overlay
            _settings.ShowFps = !_settings.ShowFps;
            ApplyThemeChange();
        });

        // Custom Monitor Sprite on the left
        if (_sprMonitor is not null && rect.Width >= 420)
        {
            g.DrawImage(_sprMonitor, rect.Left + 18, rect.Top + (rect.Height - 56) / 2, 56, 56);
        }

        int textX = rect.Width >= 420 ? rect.Left + 88 : rect.Left + 18;
        using var lblFont = new Font("Segoe UI", Px(11.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var mutedBrush = new SolidBrush(Color.FromArgb(145, 160, 180));
        using var accentBrush = new SolidBrush(palette.Primary);

        ResponsiveText.Draw(g, "FRAME RATE", lblFont, mutedBrush, new RectangleF(textX, rect.Top + Px(11), Math.Max(1, Math.Min(Px(170), rect.Right - textX - 140)), Px(19)));

        string fpsStr = _metrics.Fps.HasValue ? _metrics.Fps.Value.ToString(CultureInfo.InvariantCulture) : "0";
        float heroSize = Math.Clamp(Math.Min(rect.Height * 0.36f, rect.Width * 0.14f), 28f, 64f);
        using var heroFont = new Font("Segoe UI", heroSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var heroBrush = new SolidBrush(_metrics.Fps.HasValue ? TextMainColor : TextMutedColor);
        ResponsiveText.Draw(g, fpsStr, heroFont, heroBrush, new RectangleF(textX - 2, rect.Top + Px(32), Math.Max(1, Math.Min(Px(170), rect.Right - textX - 12)), Math.Max(6f, Math.Min(heroFont.Height + 5, rect.Height - Px(62)))));

        double? dispFtMs = _metrics.FrameTimeMs.HasValue
            ? _metrics.FrameTimeMs.Value
            : (_metrics.Fps is > 0 ? 1000.0 / _metrics.Fps.Value : null);
        if (!_metrics.IsEtwActive && !_settings.SafeAntiCheatMode)
        {
            DrawActionLink(g, new Rectangle(textX - 4, rect.Bottom - (int)Px(30), (int)Px(118), 22),
                "Enable FPS", palette.Secondary, true, Program.EnableOneTimeElevatedSensors);
        }
        else
        {
            string ftStr = dispFtMs.HasValue
                ? $"{dispFtMs.Value.ToString("0.0", CultureInfo.InvariantCulture)} ms"
                : "IDLE";
            using var ftFont = new Font("Segoe UI", Px(12.5f), FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString(ftStr, ftFont, accentBrush, textX, rect.Bottom - Px(26), StringFormat.GenericTypographic);
        }

        // Circular Frame-Time Ring (Concept 1 Hybrid)
        if (rect.Width >= 480 && rect.Height >= 130)
        {
            int ringSz = (int)Math.Clamp(rect.Height * 0.44f, 64f, 88f);
            int ringX = textX + (int)Px(118);
            int ringY = rect.Top + (rect.Height - ringSz) / 2 + 4;
            float ftRatio = _metrics.Fps is > 0 ? Math.Clamp(_metrics.Fps.Value / (float)Math.Max(60, _settings.FpsTargetCap), 0f, 1f) : 0f;
            DrawCircularRingGauge(g, new Rectangle(ringX, ringY, ringSz, ringSz), ftRatio, palette.Primary, palette.Secondary,
                dispFtMs.HasValue ? $"{dispFtMs.Value.ToString("0.0", CultureInfo.InvariantCulture)} ms" : "-- ms", "FRAME TIME");
        }

        // Right side: Reset + HUD badge + 1% Low / Min / Avg / Max + Sparkline
        int graphX = Math.Max(textX + (rect.Width >= 480 ? (int)Px(220) : (int)Px(124)), rect.Left + (int)(rect.Width * 0.38));
        int graphW = rect.Right - graphX - 18;

        int hudLeft = rect.Right - 134;
        DrawHudPill(g, new Rectangle(hudLeft, rect.Top + 12, 62, 22), _settings.ShowFps, palette.Primary, () =>
        {
            _settings.ShowFps = !_settings.ShowFps;
            ApplyThemeChange();
        });
        DrawActionLink(g, new Rectangle(rect.Right - 66, rect.Top + 12, 50, 22), "Reset", palette.Secondary, false, ResetFpsStats);

        int plotTop = rect.Top + 42;
        if (_settings.WidgetFpsStatsEnabled && graphW >= 130)
        {
            string lowS = _onePctLowFps == 0 ? "--" : _onePctLowFps.ToString(CultureInfo.InvariantCulture);
            string low01S = _pointOnePctLowFps == 0 ? "--" : _pointOnePctLowFps.ToString(CultureInfo.InvariantCulture);
            string minS = _minFps == int.MaxValue ? "--" : _minFps.ToString(CultureInfo.InvariantCulture);
            string avgS = _fpsSamples == 0 ? "--" : ((int)Math.Round(_fpsSum / (double)_fpsSamples)).ToString(CultureInfo.InvariantCulture);
            string maxS = _maxFps == 0 ? "--" : _maxFps.ToString(CultureInfo.InvariantCulture);

            string statsText = graphW >= 320
                ? $"1% {lowS}  \u00B7  0.1% {low01S}  \u00B7  MIN {minS}  \u00B7  AVG {avgS}  \u00B7  MAX {maxS}"
                : $"1% {lowS}  \u00B7  MIN {minS}  \u00B7  AVG {avgS}  \u00B7  MAX {maxS}";
            using var stFont = new Font("Segoe UI", Px(11f), FontStyle.Bold, GraphicsUnit.Pixel);
            using var stSf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            int topAvailW = (hudLeft - 10) - graphX;
            if (topAvailW >= 220)
            {
                ResponsiveText.Draw(g, statsText, stFont, mutedBrush, new RectangleF(graphX, rect.Top + 15, topAvailW, 18), stSf);
            }
            else
            {
                ResponsiveText.Draw(g, statsText, stFont, mutedBrush, new RectangleF(graphX, rect.Top + 38, Math.Max(40, graphW), 18), stSf);
                plotTop = rect.Top + 58;
            }
        }

        if (_settings.DashboardShowTrace && graphW >= 110)
        {
            var plot = new Rectangle(graphX, plotTop, graphW, rect.Bottom - plotTop - 14);
            if (plot.Height >= 28)
            {
                float fpsCap = Math.Max(_settings.FpsTargetCap, _smoothedFps > 240 ? 360f : (_smoothedFps > 144 ? 240f : 144f));
                DrawSparkline(g, plot, _fpsHistory, hovered ? palette.Secondary : palette.Primary, fpsCap, fillArea: true);
            }
        }
    }

    private void DrawStudioGpuButton(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        DrawInteractiveCardShell(g, rect, palette.CardBg, palette.Primary, () =>
        {
            _settings.ShowGpu = !_settings.ShowGpu;
            ApplyThemeChange();
        });

        bool igpuNoTemp = _metrics.IsIntegratedGpu && !_metrics.GpuTempC.HasValue;
        int gpuRightReserved = 24;
        if (rect.Width >= 250 && rect.Height >= 145 && !igpuNoTemp)
        {
            int gaugeSz = (int)Math.Clamp(rect.Height * 0.44f, 68f, 92f);
            float dispTemp = _settings.SmoothAnimationsEnabled && _metrics.GpuTempC.HasValue ? _smoothedGpuTemp : (_metrics.GpuTempC ?? 0f);
            float tempFrac = _metrics.GpuTempC.HasValue ? Math.Clamp(dispTemp / 100f, 0f, 1f) : 0f;
            Color gaugeCol = _metrics.GpuTempC.HasValue ? ResolveThermalColor(_metrics.GpuTempC.Value, palette.Primary) : palette.Primary;
            DrawThermalArcGauge(g, new Rectangle(rect.Right - gaugeSz - 16, rect.Top + 38, gaugeSz, gaugeSz),
                tempFrac, gaugeCol, palette.Secondary, _metrics.GpuTempC.HasValue ? $"{Math.Round(_metrics.GpuTempC.Value):0}\u00B0" : "N/A", "TEMP");
            gpuRightReserved = gaugeSz + 26;
        }
        else if (_sprGpu is not null && rect.Width >= 205 && rect.Height >= 115)
        {
            g.DrawImage(_sprGpu, rect.Right - 68, rect.Top + 38, 52, 52);
            gpuRightReserved = 76;
        }

        using var lblFont = new Font("Segoe UI", Px(12f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var accentBrush = new SolidBrush(palette.Primary);
        using var mutedBrush = new SolidBrush(Color.FromArgb(145, 160, 180));
        using var titleSf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        ResponsiveText.Draw(g, igpuNoTemp ? "INTEGRATED GPU" : "GRAPHICS (GPU)", lblFont, accentBrush, new RectangleF(rect.Left + 16, rect.Top + Px(11), Math.Max(1, rect.Width - 96), Px(19)), titleSf);
        DrawHudPill(g, new Rectangle(rect.Right - 74, rect.Top + 11, 60, 20), _settings.ShowGpu, palette.Primary, () =>
        {
            _settings.ShowGpu = !_settings.ShowGpu;
            ApplyThemeChange();
        });

        string heroStr = igpuNoTemp
            ? (_metrics.GpuUsagePct.HasValue ? $"{Math.Round(_metrics.GpuUsagePct.Value):0}%" : "0%")
            : FormatTempDashboard(_metrics.GpuTempC);
        Color heroCol = igpuNoTemp
            ? TextMainColor
            : (_metrics.GpuTempC.HasValue ? ResolveThermalColor(_metrics.GpuTempC.Value, TextMainColor) : TextMutedColor);

        int gpuMaxTextW = Math.Max(64, rect.Width - gpuRightReserved - 16);
        float valSize = Math.Clamp(Math.Min(rect.Height * 0.24f, rect.Width * 0.16f), 20f, 38f);
        using var valFont = new Font("Segoe UI", valSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var valBrush = new SolidBrush(heroCol);
        float heroY = rect.Top + Px(34);
        ResponsiveText.Draw(g, heroStr, valFont, valBrush, new RectangleF(rect.Left + 14, heroY, gpuMaxTextW, valFont.Height + 4), titleSf);

        float subY = heroY + valFont.Height + 2;
        string? gpuSub = igpuNoTemp ? "SHARED THERMAL" : _metrics.GpuName;
        if (!string.IsNullOrWhiteSpace(gpuSub) && subY + Px(14) <= rect.Bottom - 36)
        {
            using var subFont = new Font("Segoe UI", Px(10.5f), FontStyle.Bold, GraphicsUnit.Pixel);
            ResponsiveText.Draw(g, gpuSub, subFont, mutedBrush, new RectangleF(rect.Left + 16, subY, gpuMaxTextW, Px(16)), titleSf);
            subY += Px(16);
        }

        if (subY + Px(14) <= rect.Bottom - 34)
        {
            var extras = new List<string>(4);
            if (_metrics.GpuVramUsedGb.HasValue)
            {
                string vr = _metrics.GpuVramTotalGb is > 0f
                    ? $"VRAM {_metrics.GpuVramUsedGb.Value.ToString("0.0", CultureInfo.InvariantCulture)}/{Math.Round(_metrics.GpuVramTotalGb.Value):0}G"
                    : $"VRAM {_metrics.GpuVramUsedGb.Value.ToString("0.0", CultureInfo.InvariantCulture)}G";
                extras.Add(vr);
            }
            if (_metrics.GpuPowerW.HasValue) extras.Add($"{Math.Round(_metrics.GpuPowerW.Value):0}W");
            if (_metrics.GpuClockMhz.HasValue) extras.Add($"{Math.Round(_metrics.GpuClockMhz.Value):0} MHz");
            if (_metrics.GpuFanPct.HasValue) extras.Add($"Fan {Math.Round(_metrics.GpuFanPct.Value):0}%");

            if (extras.Count > 0)
            {
                using var exFont = new Font("Segoe UI", Px(10f), FontStyle.Bold, GraphicsUnit.Pixel);
                using var secBr = new SolidBrush(palette.Secondary);
                ResponsiveText.Draw(g, string.Join(" \u00B7 ", extras), exFont, secBr, new RectangleF(rect.Left + 16, subY, gpuMaxTextW, Px(15)), titleSf);
            }
        }

        DrawMetricLoadBar(g, rect, "UTILIZATION", _metrics.GpuUsagePct, _smoothedGpuLoad, palette.Primary);
    }

    private void DrawStudioCpuButton(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        DrawInteractiveCardShell(g, rect, palette.CardBg, palette.Secondary, () =>
        {
            _settings.ShowCpu = !_settings.ShowCpu;
            ApplyThemeChange();
        });

        int cpuRightReserved = 24;
        if (rect.Width >= 250 && rect.Height >= 145)
        {
            int gaugeSz = (int)Math.Clamp(rect.Height * 0.42f, 64f, 86f);
            float loadFrac = Math.Clamp(_smoothedCpuLoad / 100f, 0f, 1f);
            DrawCircularRingGauge(g, new Rectangle(rect.Right - gaugeSz - 16, rect.Top + 38, gaugeSz, gaugeSz),
                loadFrac, palette.Secondary, palette.Primary, $"{Math.Round(_smoothedCpuLoad):0}%", "LOAD");
            cpuRightReserved = gaugeSz + 26;
        }
        else if (_sprCpu is not null && rect.Width >= 205 && rect.Height >= 115)
        {
            g.DrawImage(_sprCpu, rect.Right - 68, rect.Top + 38, 52, 52);
            cpuRightReserved = 76;
        }

        using var lblFont = new Font("Segoe UI", Px(12f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var accentBrush = new SolidBrush(palette.Secondary);
        using var titleSf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        ResponsiveText.Draw(g, "PROCESSOR (CPU)", lblFont, accentBrush, new RectangleF(rect.Left + 16, rect.Top + Px(11), Math.Max(1, rect.Width - 96), Px(19)), titleSf);
        DrawHudPill(g, new Rectangle(rect.Right - 74, rect.Top + 11, 60, 20), _settings.ShowCpu, palette.Secondary, () =>
        {
            _settings.ShowCpu = !_settings.ShowCpu;
            ApplyThemeChange();
        });

        string heroStr = FormatTempDashboard(_metrics.CpuTempC);
        Color heroCol = _metrics.CpuTempC.HasValue ? ResolveThermalColor(_metrics.CpuTempC.Value, TextMainColor) : TextMutedColor;

        int cpuMaxTextW = Math.Max(64, rect.Width - cpuRightReserved - 16);
        float valSize = Math.Clamp(Math.Min(rect.Height * 0.24f, rect.Width * 0.16f), 20f, 38f);
        using var valFont = new Font("Segoe UI", valSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var valBrush = new SolidBrush(heroCol);
        float heroY = rect.Top + Px(34);
        ResponsiveText.Draw(g, heroStr, valFont, valBrush, new RectangleF(rect.Left + 14, heroY, cpuMaxTextW, valFont.Height + 4), titleSf);

        float subY = heroY + valFont.Height + 2;
        if (!_metrics.CpuTempC.HasValue && _settings.SafeAntiCheatMode && subY + Px(22) <= rect.Bottom - 36)
        {
            DrawActionLink(g, new Rectangle(rect.Left + 14, (int)subY, Math.Min(cpuMaxTextW, (int)Px(134)), (int)Px(22)), "Safe Mode (Enable)", palette.Secondary, true, () =>
            {
                _settings.SafeAntiCheatMode = false;
                ApplyThemeChange();
            });
        }
        else if (!_metrics.CpuTempC.HasValue && !_settings.SafeAntiCheatMode && !Program.IsRunningAsAdministrator() && subY + Px(22) <= rect.Bottom - 36)
        {
            DrawActionLink(g, new Rectangle(rect.Left + 14, (int)subY, Math.Min(cpuMaxTextW, (int)Px(112)), (int)Px(22)), "Enable Temps", palette.Secondary, true, Program.EnableOneTimeElevatedSensors);
        }
        else if (!string.IsNullOrWhiteSpace(_metrics.CpuName) && subY + Px(14) <= rect.Bottom - 36)
        {
            using var subFont = new Font("Segoe UI", Px(10.5f), FontStyle.Bold, GraphicsUnit.Pixel);
            using var muted = new SolidBrush(TextMutedColor);
            string cpuSub = _metrics.CpuTempC.HasValue ? _metrics.CpuName : $"{_metrics.CpuName} \u00B7 No Sensor";
            ResponsiveText.Draw(g, cpuSub, subFont, muted, new RectangleF(rect.Left + 16, subY, cpuMaxTextW, Px(16)), titleSf);
            subY += Px(16);

            if (subY + Px(14) <= rect.Bottom - 34 && (_metrics.CpuPowerW.HasValue || _metrics.CpuClockMhz.HasValue))
            {
                var cExtras = new List<string>(2);
                if (_metrics.CpuPowerW.HasValue) cExtras.Add($"{Math.Round(_metrics.CpuPowerW.Value):0}W");
                if (_metrics.CpuClockMhz.HasValue) cExtras.Add($"{Math.Round(_metrics.CpuClockMhz.Value):0} MHz");
                using var exFont = new Font("Segoe UI", Px(10f), FontStyle.Bold, GraphicsUnit.Pixel);
                using var primBr = new SolidBrush(palette.Primary);
                ResponsiveText.Draw(g, string.Join(" \u00B7 ", cExtras), exFont, primBr, new RectangleF(rect.Left + 16, subY, cpuMaxTextW, Px(15)), titleSf);
            }
        }

        DrawMetricLoadBar(g, rect, "LOAD", _metrics.CpuUsagePct, _smoothedCpuLoad, palette.Secondary);
    }

    private void DrawStudioRamButton(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        // Clicking RAM button cycles RAM format (GB -> % -> Both) live!
        DrawInteractiveCardShell(g, rect, palette.CardBg, palette.Primary, () =>
        {
            _settings.RamFormat = (RamDisplayFormat)(((int)_settings.RamFormat + 1) % 3);
            ApplyThemeChange();
        });

        int ramIconW = 24;
        if (_sprRam is not null && rect.Width >= 205 && rect.Height >= 115)
        {
            g.DrawImage(_sprRam, rect.Right - 68, rect.Top + 38, 52, 52);
            ramIconW = 76;
        }

        using var lblFont = new Font("Segoe UI", Px(12f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var accentBrush = new SolidBrush(palette.Primary);
        using var mutedBrush = new SolidBrush(Color.FromArgb(145, 160, 180));
        using var titleSf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        bool showCleanPill = rect.Width >= 245;
        ResponsiveText.Draw(g, "MEMORY (RAM)", lblFont, accentBrush, new RectangleF(rect.Left + 16, rect.Top + Px(11), Math.Max(1, rect.Width - (showCleanPill ? 148 : 96)), Px(19)), titleSf);
        if (showCleanPill)
        {
            bool cleaned = Environment.TickCount64 < _ramCleanedUntilMs;
            DrawActionLink(g, new Rectangle(rect.Right - 134, rect.Top + 11, 54, 20), cleaned ? $"+{_ramFreedMb}M" : "Clean", palette.Secondary, cleaned, () =>
            {
                _ramFreedMb = Services.SystemQolService.CleanStandbyMemory();
                _ramCleanedUntilMs = Environment.TickCount64 + 2200;
                Services.AudioCueService.PlayClick(_settings.AudioFeedbackEnabled);
                Invalidate();
            });
        }
        DrawHudPill(g, new Rectangle(rect.Right - 74, rect.Top + 11, 60, 20), _settings.ShowRam, palette.Primary, () =>
        {
            _settings.ShowRam = !_settings.ShowRam;
            ApplyThemeChange();
        });

        int ramMaxW = Math.Max(64, rect.Width - ramIconW - 16);
        string ramGb = _metrics.RamUsedGb.HasValue
            ? $"{_metrics.RamUsedGb.Value.ToString("0.0", CultureInfo.InvariantCulture)} GB"
            : "N/A";
        float valSize = Math.Clamp(Math.Min(rect.Height * 0.22f, rect.Width * 0.15f), 17f, rect.Height < 120 ? 22f : 36f);
        using var valFont = new Font("Segoe UI", valSize, FontStyle.Bold, GraphicsUnit.Pixel);
        float heroY = rect.Top + (rect.Height < 120 ? Px(28) : Px(34));
        ResponsiveText.Draw(g, ramGb, valFont, TextMainBrush, new RectangleF(rect.Left + 14, heroY, ramMaxW, valFont.Height + 4), titleSf);

        if (_metrics.RamTotalGb.HasValue)
        {
            using var subFont = new Font("Segoe UI", Px(11f), FontStyle.Bold, GraphicsUnit.Pixel);
            string subStr = $"OF {_metrics.RamTotalGb.Value:0} GB ({_settings.RamFormat})";
            float subY = heroY + valFont.Height + 2;
            if (rect.Height < 120)
            {
                SizeF valSz = g.MeasureString(ramGb, valFont, 300, StringFormat.GenericTypographic);
                float inlineX = rect.Left + 22 + valSz.Width;
                if (rect.Right - ramIconW - inlineX > 45)
                {
                    ResponsiveText.Draw(g, subStr, subFont, mutedBrush, new RectangleF(inlineX, heroY + (valFont.Height - subFont.Height) * 0.65f, rect.Right - ramIconW - inlineX, subFont.Height + 2), titleSf);
                }
            }
            else if (subY + Px(14) <= rect.Bottom - 38)
            {
                ResponsiveText.Draw(g, subStr, subFont, mutedBrush, new RectangleF(rect.Left + 16, subY, ramMaxW, Px(16)), titleSf);
            }
        }

        DrawMetricLoadBar(g, rect, "USED", _metrics.RamUsagePct, _metrics.RamUsagePct ?? 0f, palette.Primary);
    }

    private void DrawMetricLoadBar(Graphics g, Rectangle rect, string label, float? rawPct, float smoothedPct, Color accent)
    {
        int barX = rect.Left + (int)Px(16);
        int barW = rect.Width - (int)Px(32);
        int barY = rect.Bottom - (int)Px(18);
        if (barW <= 0) return;
        string pctStr = rawPct.HasValue ? $"{Math.Round(rawPct.Value):0}%" : "0%";

        using var lFont = new Font("Segoe UI", Px(11.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var muted = new SolidBrush(Color.FromArgb(140, 155, 175));
        using var accBrush = new SolidBrush(accent);
        using var rSf = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };

        float labelH = Px(19);
        var labelBox = new RectangleF(barX, barY - labelH - Px(3), barW * .72f, labelH);
        var valueBox = new RectangleF(labelBox.Right, labelBox.Y, barW - labelBox.Width, labelH);
        ResponsiveText.Draw(g, label, lFont, muted, labelBox);
        ResponsiveText.Draw(g, pctStr, lFont, accBrush, valueBox, rSf);

        // Segmented Cyber-LED Bar (Concept 1 & 2 Hybrid)
        int segCount = Math.Clamp(barW / Math.Max(1, (int)Px(12)), 1, 24);
        float segGap = Px(2.5f);
        float segW = (barW - segGap * (segCount - 1)) / segCount;
        int litCount = (int)Math.Round(segCount * Math.Clamp(smoothedPct / 100f, 0f, 1f));
        Color segTrackCol = _settings.IsDayMode ? Color.FromArgb(225, 232, 240) : Color.FromArgb(24, 31, 44);
        using var tBrush = new SolidBrush(segTrackCol);
        using var litBrush = new LinearGradientBrush(
            new RectangleF(barX, barY, Math.Max(10, barW), 8),
            accent,
            Color.FromArgb(255, Math.Min(255, accent.R + 40), Math.Min(255, accent.G + 40), Math.Min(255, accent.B + 40)),
            LinearGradientMode.Horizontal);

        for (int i = 0; i < segCount; i++)
        {
            float sx = barX + i * (segW + segGap);
            using var segPath = CreateRoundedRect(new RectangleF(sx, barY, Math.Max(2f, segW), 8), 2f);
            g.FillPath(i < litCount ? litBrush : tBrush, segPath);
        }
    }

    private static GraphicsPath CreateChamferedRect(RectangleF r, float c)
    {
        float k = Math.Min(c, Math.Min(r.Width, r.Height) * 0.25f);
        var path = new GraphicsPath();
        path.AddPolygon(new PointF[]
        {
            new(r.Left + k, r.Top),
            new(r.Right - k, r.Top),
            new(r.Right, r.Top + k),
            new(r.Right, r.Bottom - k),
            new(r.Right - k, r.Bottom),
            new(r.Left + k, r.Bottom),
            new(r.Left, r.Bottom - k),
            new(r.Left, r.Top + k)
        });
        path.CloseFigure();
        return path;
    }

    private void DrawCircularRingGauge(Graphics g, Rectangle rect, float fraction, Color primary, Color secondary, string centerText, string subText)
    {
        if (rect.Width < 30 || rect.Height < 30) return;
        float stroke = Math.Max(4f, rect.Width * 0.085f);
        RectangleF arcRect = new(rect.Left + stroke / 2f, rect.Top + stroke / 2f, rect.Width - stroke, rect.Height - stroke);

        using var trackPen = new Pen(_settings.IsDayMode ? Color.FromArgb(220, 228, 238) : Color.FromArgb(30, 38, 52), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(trackPen, arcRect, 0, 360);

        float sweep = Math.Clamp(fraction, 0f, 1f) * 360f;
        if (sweep >= 4f)
        {
            using var glowPen = new Pen(Color.FromArgb(45, primary), stroke + 4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var arcPen = new Pen(primary, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(glowPen, arcRect, -90f, sweep);
            g.DrawArc(arcPen, arcRect, -90f, sweep);
        }

        using var valFont = new Font("Segoe UI", Math.Clamp(rect.Width * 0.19f, 10f, 16f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var subFont = new Font("Segoe UI", Math.Clamp(rect.Width * 0.105f, 7.5f, 10f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var valBrush = new SolidBrush(TextMainColor);
        using var subBrush = new SolidBrush(TextMutedColor);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        ResponsiveText.Draw(g, centerText, valFont, valBrush, new RectangleF(rect.Left, rect.Top + rect.Height * 0.24f, rect.Width, rect.Height * 0.34f), sf);
        ResponsiveText.Draw(g, subText, subFont, subBrush, new RectangleF(rect.Left, rect.Top + rect.Height * 0.56f, rect.Width, rect.Height * 0.24f), sf);
    }

    private void DrawThermalArcGauge(Graphics g, Rectangle rect, float fraction, Color primary, Color secondary, string centerText, string subText)
    {
        if (rect.Width < 36 || rect.Height < 36) return;
        float stroke = Math.Max(4.5f, rect.Width * 0.09f);
        RectangleF arcRect = new(rect.Left + stroke / 2f, rect.Top + stroke / 2f, rect.Width - stroke, rect.Height - stroke);

        using var trackPen = new Pen(_settings.IsDayMode ? Color.FromArgb(220, 228, 238) : Color.FromArgb(30, 38, 52), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(trackPen, arcRect, 135f, 270f);

        float sweep = Math.Clamp(fraction, 0f, 1f) * 270f;
        if (sweep >= 4f)
        {
            using var glowPen = new Pen(Color.FromArgb(50, primary), stroke + 4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var arcPen = new Pen(primary, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(glowPen, arcRect, 135f, sweep);
            g.DrawArc(arcPen, arcRect, 135f, sweep);
        }

        using var valFont = new Font("Segoe UI", Math.Clamp(rect.Width * 0.22f, 11f, 18f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var subFont = new Font("Segoe UI", Math.Clamp(rect.Width * 0.11f, 7.5f, 10f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var valBrush = new SolidBrush(TextMainColor);
        using var subBrush = new SolidBrush(TextMutedColor);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        ResponsiveText.Draw(g, centerText, valFont, valBrush, new RectangleF(rect.Left, rect.Top + rect.Height * 0.28f, rect.Width, rect.Height * 0.34f), sf);
        ResponsiveText.Draw(g, subText, subFont, subBrush, new RectangleF(rect.Left, rect.Top + rect.Height * 0.60f, rect.Width, rect.Height * 0.24f), sf);
    }

    private void DrawUpdateProgressBar(Graphics g, Rectangle rect, DashboardPalette palette, bool compact)
    {
        using var shell = CreateRoundedRect(rect, 8f);
        using var bg = new SolidBrush(_settings.IsDayMode ? Color.FromArgb(240, 245, 252) : Color.FromArgb(235, 11, 16, 26));
        using var border = new Pen(Color.FromArgb(140, palette.Primary), 1f);
        g.FillPath(bg, shell);
        g.DrawPath(border, shell);

        int pad = compact ? 6 : 10;
        int trackH = compact ? 5 : 8;
        int trackY = rect.Bottom - trackH - (compact ? 4 : 7);
        int trackW = rect.Width - pad * 2;
        using var track = CreateRoundedRect(new RectangleF(rect.Left + pad, trackY, trackW, trackH), trackH / 2f);
        using var trackBrush = new SolidBrush(_settings.IsDayMode ? Color.FromArgb(203, 213, 225) : Color.FromArgb(30, 40, 56));
        g.FillPath(trackBrush, track);

        int fillW = (int)(trackW * Math.Clamp(_updatePercent / 100.0, 0.0, 1.0));
        if (fillW >= 6)
        {
            using var fill = CreateRoundedRect(new RectangleF(rect.Left + pad, trackY, fillW, trackH), trackH / 2f);
            using var grad = new LinearGradientBrush(new Rectangle(rect.Left + pad, trackY, Math.Max(8, fillW), trackH), palette.Secondary, palette.Primary, LinearGradientMode.Horizontal);
            g.FillPath(grad, fill);
            if (_settings.SmoothAnimationsEnabled)
            {
                int shimX = rect.Left + pad + (int)(fillW * _shimmerPhase) - 20;
                using var prevClip = g.Clip;
                g.SetClip(fill);
                using var shim = new SolidBrush(Color.FromArgb(95, 255, 255, 255));
                g.FillRectangle(shim, shimX, trackY, 24, trackH);
                g.Clip = prevClip;
            }
        }

        using var font = new Font("Segoe UI", compact ? 10.5f : 11.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(TextMainColor);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        string txt = string.IsNullOrWhiteSpace(_updateProgressText) ? $"Updating... {_updatePercent:0}%" : _updateProgressText;
        ResponsiveText.Draw(g, txt, font, brush, new RectangleF(rect.Left + pad, rect.Top + (compact ? 3 : 5), trackW, 16), sf);
    }

    private void DrawHudPill(Graphics g, Rectangle rect, bool isOn, Color accent, Action onClick)
    {
        _clickTargets.Add(new ClickTarget(rect, onClick));
        bool hov = rect.Contains(_mousePos);

        using var path = CreateRoundedRect(rect, 10f);
        Color pillBg = _settings.IsDayMode
            ? (isOn ? Color.FromArgb(hov ? 60 : 38, accent) : Color.FromArgb(hov ? 226 : 236, 232, 240))
            : (isOn ? Color.FromArgb(hov ? 70 : 42, accent) : Color.FromArgb(hov ? 34 : 20, 255, 255, 255));
        using var bg = new SolidBrush(pillBg);
        g.FillPath(bg, path);
        if (_settings.IsDayMode)
        {
            using var pRim = new Pen(isOn ? Color.FromArgb(110, accent) : Color.FromArgb(195, 206, 220), 1f);
            g.DrawPath(pRim, path);
        }

        using var dot = new SolidBrush(isOn ? accent : Color.FromArgb(100, 112, 130));
        g.FillEllipse(dot, rect.Left + 7, rect.Top + 7, 6, 6);

        using var font = new Font("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        Color txtCol = _settings.IsDayMode
            ? (isOn ? Color.FromArgb(255, 15, 23, 42) : Color.FromArgb(255, 88, 102, 122))
            : (isOn ? Color.White : Color.FromArgb(145, 158, 175));
        using var txt = new SolidBrush(txtCol);
        using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString("HUD", font, txt, new RectangleF(rect.Left + 17, rect.Top, rect.Width - 20, rect.Height), sf);
    }

    private bool DrawInteractiveCardShell(Graphics g, Rectangle rect, Color cardBg, Color accent, Action onClick)
    {
        if (rect.Width < 4 || rect.Height < 4) return false;
        _clickTargets.Add(new ClickTarget(rect, onClick));
        bool hovered = rect.Contains(_mousePos);

        Color topCol = _settings.IsDayMode
            ? Color.FromArgb(cardBg.A, Math.Max(235, cardBg.R - (hovered ? 8 : 2)), Math.Max(238, cardBg.G - (hovered ? 6 : 1)), Math.Max(242, cardBg.B - (hovered ? 4 : 0)))
            : Color.FromArgb(cardBg.A, Math.Min(255, cardBg.R + (hovered ? 12 : 7)), Math.Min(255, cardBg.G + (hovered ? 14 : 8)), Math.Min(255, cardBg.B + (hovered ? 18 : 11)));
        using var path = CreateRoundedRect(rect, Math.Min(Px(20), Math.Min(rect.Width, rect.Height) / 2f));
        using var bg = new LinearGradientBrush(rect, topCol, cardBg, LinearGradientMode.Vertical);
        using var border = new Pen(hovered ? Color.FromArgb(150, accent) : CardBorderColor, 1f);
        g.FillPath(bg, path);
        g.DrawPath(border, path);

        using var specPen = new Pen(Color.FromArgb(hovered ? 42 : 20, 255, 255, 255), 1f);
        g.DrawLine(specPen, rect.Left + 14, rect.Top + 1, rect.Right - 14, rect.Top + 1);
        return hovered;
    }

    private void DrawCardSurface(Graphics g, Rectangle rect, Color cardBg, Color borderColor)
    {
        if (rect.Width < 4 || rect.Height < 4) return;
        using var path = CreateChamferedRect(rect, 9f);
        Color topCol = _settings.IsDayMode
            ? Color.FromArgb(cardBg.A, 252, 253, 255)
            : Color.FromArgb(cardBg.A, Math.Min(255, cardBg.R + 7), Math.Min(255, cardBg.G + 8), Math.Min(255, cardBg.B + 11));
        using var bg = new LinearGradientBrush(rect, topCol, cardBg, LinearGradientMode.Vertical);
        using var border = new Pen(_settings.IsDayMode ? CardBorderColor : borderColor, 1f);
        g.FillPath(bg, path);
        g.DrawPath(border, path);
    }

    private void DrawSpotifyDeck(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        Color spotifyGreen = Color.FromArgb(255, 0x1D, 0xB9, 0x54);
        Color chanAccent = _activeMixerChannel switch
        {
            AudioMixerChannel.Game => palette.Primary,
            AudioMixerChannel.Discord => Color.FromArgb(255, 88, 101, 242),
            AudioMixerChannel.Browser => palette.Secondary,
            _ => spotifyGreen
        };
        DrawCardSurface(g, rect, palette.CardBg, Color.FromArgb(255, 32, 38, 50));

        bool showArt = _sprVinyl is not null && rect.Width >= 290 && rect.Height >= 78;
        int contentX = rect.Left + (showArt ? 78 : 16);
        if (showArt)
        {
            float vCx = rect.Left + 14 + 27f;
            float vCy = rect.Top + (rect.Height - 54) / 2f + 27f;
            var st = g.Save();
            g.TranslateTransform(vCx, vCy);
            if (_settings.SmoothAnimationsEnabled && _vinylAngle != 0f)
            {
                g.RotateTransform(_vinylAngle);
            }
            g.DrawImage(_sprVinyl!, -27f, -27f, 54f, 54f);
            g.Restore(st);
        }

        using var lblFont = new Font("Segoe UI", Px(11.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var trackFont = new Font("Segoe UI", Px(13.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var volFont = new Font("Segoe UI", Px(11f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var chanBrush = new SolidBrush(chanAccent);
        using var greenBrush = new SolidBrush(spotifyGreen);
        using var mutedBrush = new SolidBrush(TextMutedColor);
        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        string displayTrack = _spotifyTrack;
        int pickW = (int)Px(68);
        int sysW = rect.Width >= 330 ? (int)Px(62) : 0;
        int micW = rect.Width >= 400 ? (int)Px(58) : 0;
        int pickH = (int)Px(22);
        var pickRect = new Rectangle(rect.Right - pickW - 10, rect.Top + 7, pickW, pickH);
        DrawActionLink(g, pickRect, "Songs", spotifyGreen, false, OpenSpotifySongPicker);

        int titleRightLimit = pickRect.Left - 6;
        if (sysW > 0)
        {
            _sysVolRect = new Rectangle(pickRect.Left - sysW - 4, rect.Top + 7, sysW, pickH);
            string sysTxt = _sysMuted ? "Sys Off" : $"Sys {(int)Math.Round(_sysVolume * 100)}%";
            DrawActionLink(g, _sysVolRect, sysTxt, _sysMuted ? Color.FromArgb(240, 88, 96) : palette.Secondary, _sysMuted, () =>
            {
                if (SpotifyAudioMixer.ToggleMasterMute())
                {
                    _sysMuted = !_sysMuted;
                    Services.AudioCueService.PlayClick(_settings.AudioFeedbackEnabled);
                    Invalidate();
                }
            });
            titleRightLimit = _sysVolRect.Left - 6;
        }

        if (micW > 0)
        {
            var micRect = new Rectangle(_sysVolRect.Left - micW - 4, rect.Top + 7, micW, pickH);
            DrawActionLink(g, micRect, _metrics.IsMicMuted ? "Mic Off" : "Mic On",
                _metrics.IsMicMuted ? Color.FromArgb(245, 88, 96) : palette.Primary,
                _metrics.IsMicMuted, () => ToggleMicMuteRequested?.Invoke());
            titleRightLimit = micRect.Left - 6;
        }

        g.DrawString(_mediaSourceLabel, lblFont, greenBrush, contentX, rect.Top + 9, StringFormat.GenericTypographic);
        float songY = rect.Top + 10 + Px(15);
        ResponsiveText.Draw(g, displayTrack, trackFont, _spotifyRunning ? TextMainBrush : mutedBrush,
            new RectangleF(contentX, songY, Math.Max(1, titleRightLimit - contentX), Math.Max(Px(20), trackFont.Height + 2)), sf);

        // Sonar Per-App Mixer Channel Tabs (Music | Game | Discord | Web) when height >= 98
        int btnY = rect.Bottom - 27;
        if (rect.Height >= 98 && rect.Width >= 320)
        {
            int chY = rect.Bottom - 50;
            (AudioMixerChannel Ch, string Name)[] chans =
            [
                (AudioMixerChannel.Music, "Music"),
                (AudioMixerChannel.Game, "Game"),
                (AudioMixerChannel.Discord, "Discord"),
                (AudioMixerChannel.Browser, "Web")
            ];
            int chW = Math.Min((int)Px(56), (rect.Right - contentX - 18) / 4);
            for (int i = 0; i < chans.Length; i++)
            {
                AudioMixerChannel c = chans[i].Ch;
                bool act = _activeMixerChannel == c;
                var cr = new Rectangle(contentX + i * (chW + 4), chY, chW, 19);
                DrawActionLink(g, cr, chans[i].Name, chanAccent, act, () =>
                {
                    _activeMixerChannel = c;
                    _lastSpotifyPollMs = -5000;
                    PollSpotifyTitleIfNeeded();
                    Services.AudioCueService.PlayClick(_settings.AudioFeedbackEnabled);
                    Invalidate();
                });
            }
        }

        int btnW = 26;
        int btnH = 21;
        DrawVectorIconButton(g, new Rectangle(contentX - 4, btnY, btnW, btnH), palette.Primary, false, DrawPrevIcon, () => SendMediaKey(NativeMethods.VK_MEDIA_PREV_TRACK));
        DrawVectorIconButton(g, new Rectangle(contentX + 24, btnY, btnW, btnH), spotifyGreen, true, DrawPlayPauseIcon, () => SendMediaKey(NativeMethods.VK_MEDIA_PLAY_PAUSE));
        DrawVectorIconButton(g, new Rectangle(contentX + 52, btnY, btnW, btnH), palette.Primary, false, DrawNextIcon, () => SendMediaKey(NativeMethods.VK_MEDIA_NEXT_TRACK));

        int muteX = contentX + 84;
        if (rect.Right - muteX >= 92)
        {
            var muteRect = new Rectangle(muteX, btnY, 24, btnH);
            DrawVectorIconButton(g, muteRect, _spotifyMuted ? Color.FromArgb(240, 88, 96) : chanAccent, false,
                (gr, r, c) => DrawSpeakerIcon(gr, r, c, _spotifyMuted),
                () =>
                {
                    if (SpotifyAudioMixer.ToggleChannelMute(_activeMixerChannel, _metrics.ActiveProcessName))
                    {
                        _spotifyMuted = !_spotifyMuted;
                        Invalidate();
                    }
                });

            int pctW = 38;
            int trackX = muteRect.Right + 6;
            int trackW = Math.Max(34, rect.Right - trackX - pctW - 10);
            int trackY = btnY + 8;

            _spotifyVolTrackRect = new Rectangle(trackX - 4, btnY, trackW + 8, btnH);
            using var trackPath = CreateRoundedRect(new RectangleF(trackX, trackY, trackW, 6), 3f);
            using var trackBg = new SolidBrush(_settings.IsDayMode ? Color.FromArgb(203, 213, 225) : Color.FromArgb(32, 40, 54));
            g.FillPath(trackBg, trackPath);

            float effVol = (!_channelHasSession || _spotifyMuted) ? 0f : _spotifyVolume;
            int fillW = (int)(trackW * Math.Clamp(effVol, 0f, 1f));
            if (fillW >= 4)
            {
                using var fillPath = CreateRoundedRect(new RectangleF(trackX, trackY, fillW, 6), 3f);
                g.FillPath(chanBrush, fillPath);
            }

            float thumbX = Math.Clamp(trackX + fillW - 5, trackX - 2, trackX + trackW - 8);
            g.FillEllipse(Brushes.White, thumbX, trackY - 2, 10, 10);

            string volPct = !_channelHasSession ? "IDLE" : (_spotifyMuted ? "MUTE" : $"{(int)Math.Round(_spotifyVolume * 100)}%");
            using var rSf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(volPct, volFont, mutedBrush, new RectangleF(trackX + trackW + 4, btnY, pctW, btnH), rSf);
        }
    }

    private void DrawTargetWidget(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        DrawCardSurface(g, rect, palette.CardBg, Color.FromArgb(255, 32, 38, 50));

        if (_sprGamepad is not null && rect.Width >= 190 && rect.Height >= 80)
        {
            g.DrawImage(_sprGamepad, rect.Right - 58, rect.Top + (rect.Height - 44) / 2, 44, 44);
        }

        using var lblFont = new Font("Segoe UI", Px(12f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var appFont = new Font("Segoe UI", Math.Clamp(rect.Height * 0.17f, Px(14f), Px(30f)), FontStyle.Bold, GraphicsUnit.Pixel);
        using var subFont = new Font("Segoe UI", Px(11.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var muted = new SolidBrush(Color.FromArgb(145, 160, 180));
        using var acc = new SolidBrush(_metrics.IsGameDetected ? palette.Primary : Color.FromArgb(135, 148, 168));

        ResponsiveText.Draw(g, "ACTIVE TARGET", lblFont, muted, new RectangleF(rect.Left + 16, rect.Top + 12, rect.Width - 32, Px(19)));
        string appName = string.IsNullOrWhiteSpace(_metrics.ActiveProcessName)
            ? "Desktop"
            : Path.GetFileNameWithoutExtension(_metrics.ActiveProcessName);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
        float appY = rect.Top + 12 + Px(19) + Px(3);
        float appH = Math.Max(6f, Math.Min(Math.Max(Px(30), appFont.Height + 6), rect.Bottom - appY - (rect.Height >= 76 ? Px(23) : 4)));
        int iconReserve = _sprGamepad is not null && rect.Width >= 190 && rect.Height >= 80 ? 78 : 32;
        ResponsiveText.Draw(g, appName, appFont, TextMainBrush, new RectangleF(rect.Left + 16, appY, Math.Max(1, rect.Width - iconReserve), appH), sf);

        if (rect.Height >= 76)
        {
            ResponsiveText.Draw(g, _metrics.IsGameDetected ? "\u25CF GAME DETECTED" : "\u25CB STANDBY", subFont, acc,
                new RectangleF(rect.Left + 16, rect.Bottom - 24, rect.Width - 32, 21));
        }
    }

    private void DrawClockWidget(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        DrawCardSurface(g, rect, palette.CardBg, Color.FromArgb(255, 32, 38, 50));

        using var lblFont = new Font("Segoe UI", Px(11.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var timeFont = new Font("Segoe UI", Math.Clamp(Math.Min(rect.Height * 0.21f, rect.Width * 0.16f), Px(13f), Px(26f)), FontStyle.Bold, GraphicsUnit.Pixel);
        using var subFont = new Font("Segoe UI", Px(11f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var muted = new SolidBrush(TextMutedColor);
        using var acc = new SolidBrush(_stopwatchRunning ? palette.Primary : palette.Secondary);

        g.DrawString("CLOCK", lblFont, muted, rect.Left + 14, rect.Top + 11);
        if (rect.Width >= 148)
        {
            int rstW = _stopwatchElapsed.TotalMilliseconds > 0 ? 32 : 0;
            if (rstW > 0)
            {
                DrawActionLink(g, new Rectangle(rect.Right - 38, rect.Top + 8, 30, 19), "Rst", palette.Secondary, false, () => ResetStopwatchRequested?.Invoke());
            }
            DrawActionLink(g, new Rectangle(rect.Right - 44 - rstW, rect.Top + 8, 36, 19),
                _stopwatchRunning ? "Stop" : "Tmr", palette.Primary, _stopwatchRunning, () => ToggleStopwatchRequested?.Invoke());
        }

        ResponsiveText.Draw(g, DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), timeFont, TextMainBrush,
            new RectangleF(rect.Left + 14, rect.Top + 30, rect.Width - 28, Math.Max(5, rect.Height - 54)));

        if (rect.Height >= 76)
        {
            if (_stopwatchRunning || _stopwatchElapsed.TotalMilliseconds > 0)
            {
                string swTxt = _stopwatchElapsed.TotalHours >= 1
                    ? _stopwatchElapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
                    : _stopwatchElapsed.ToString(@"mm\:ss\.f", CultureInfo.InvariantCulture);
                ResponsiveText.Draw(g, $"TMR {swTxt}", subFont, acc, new RectangleF(rect.Left + 14, rect.Bottom - 23, rect.Width - 28, 20));
            }
            else
            {
                TimeSpan up = _sessionClock.Elapsed;
                ResponsiveText.Draw(g, $"UPTIME {up:hh\\:mm\\:ss}", subFont, acc, new RectangleF(rect.Left + 14, rect.Bottom - 23, rect.Width - 28, 20));
            }
        }
    }

    private void DrawStorageWidget(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        DrawCardSurface(g, rect, palette.CardBg, Color.FromArgb(255, 32, 38, 50));

        using var lblFont = new Font("Segoe UI", Px(11.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var valFont = new Font("Segoe UI", Math.Clamp(Math.Min(rect.Height * 0.20f, rect.Width * 0.14f), Px(13f), Px(24f)), FontStyle.Bold, GraphicsUnit.Pixel);
        using var subFont = new Font("Segoe UI", Px(11f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var muted = new SolidBrush(TextMutedColor);
        using var acc = new SolidBrush(palette.Primary);

        string drv = string.IsNullOrWhiteSpace(_metrics.DriveLabel) ? "SSD" : $"SSD ({_metrics.DriveLabel})";
        ResponsiveText.Draw(g, drv, lblFont, muted, new RectangleF(rect.Left + 14, rect.Top + 11, rect.Width - 28, Px(18)));

        string freeTxt = _metrics.DriveFreeGb.HasValue
            ? $"{Math.Round(_metrics.DriveFreeGb.Value):0} GB"
            : "-- GB";
        ResponsiveText.Draw(g, freeTxt, valFont, TextMainBrush, new RectangleF(rect.Left + 14, rect.Top + 30, rect.Width - 28, Math.Max(5, rect.Height - 54)));

        if (rect.Height >= 76)
        {
            string tot = _metrics.DriveTotalGb.HasValue ? $"FREE / {Math.Round(_metrics.DriveTotalGb.Value):0}G" : "FREE";
            string tmp = _metrics.SsdTempC.HasValue ? $" \u00B7 {FormatTempDashboard(_metrics.SsdTempC)}" : string.Empty;
            ResponsiveText.Draw(g, $"{tot}{tmp}", subFont, acc, new RectangleF(rect.Left + 14, rect.Bottom - 23, rect.Width - 28, 20));
        }
    }

    private void DrawNetworkWidget(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        DrawCardSurface(g, rect, palette.CardBg, Color.FromArgb(255, 32, 38, 50));

        using var lblFont = new Font("Segoe UI", Px(12f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var muted = new SolidBrush(TextMutedColor);
        using var acc = new SolidBrush(palette.Secondary);

        g.DrawString("NETWORK", lblFont, muted, rect.Left + 16, rect.Top + 12, StringFormat.GenericTypographic);
        string dn = _metrics.NetDownMbps.HasValue ? _metrics.NetDownMbps.Value.ToString("0.0", CultureInfo.InvariantCulture) : "0.0";
        string up = _metrics.NetUpMbps.HasValue ? _metrics.NetUpMbps.Value.ToString("0.0", CultureInfo.InvariantCulture) : "0.0";
        if (rect.Height < 96)
        {
            using var valFont = new Font("Segoe UI", Math.Clamp(rect.Width * 0.085f, Px(11.5f), Px(15f)), FontStyle.Bold, GraphicsUnit.Pixel);
            ResponsiveText.Draw(g, $"\u2193 {dn}  \u2191 {up} Mbps", valFont, acc,
                new RectangleF(rect.Left + 16, rect.Bottom - valFont.Height - 12, rect.Width - 32, valFont.Height + 3));
        }
        else
        {
            using var valFont = new Font("Segoe UI", Math.Clamp(Math.Min(rect.Height * 0.17f, rect.Width * 0.11f), Px(12f), Px(20f)), FontStyle.Bold, GraphicsUnit.Pixel);
            float dnY = rect.Top + 14 + Px(18);
            float upY = Math.Min(rect.Bottom - valFont.Height - 10, dnY + valFont.Height + 4);
            ResponsiveText.Draw(g, $"\u2193 {dn} Mbps", valFont, acc, new RectangleF(rect.Left + 16, dnY, rect.Width - 32, valFont.Height + 3));
            ResponsiveText.Draw(g, $"\u2191 {up} Mbps", valFont, TextMainBrush, new RectangleF(rect.Left + 16, upY, rect.Width - 32, valFont.Height + 3));
        }
    }

    // =========================================================================
    // MINIMAL VIEW
    // =========================================================================
    private void DrawMinimalView(Graphics g, Rectangle area, DashboardPalette palette)
    {
        bool portrait = area.Width < 620 || area.Height > area.Width * 1.1f;
        int spotifyH = _settings.WidgetSpotifyEnabled ? 88 : 0;
        var mainArea = new Rectangle(area.Left, area.Top, area.Width, area.Height - (spotifyH > 0 ? spotifyH + 14 : 0));

        string fpsStr = _metrics.Fps.HasValue ? _metrics.Fps.Value.ToString(CultureInfo.InvariantCulture) : "0";
        string ftStr = _metrics.Fps is > 0
            ? $"{(1000.0 / _metrics.Fps.Value).ToString("0.0", CultureInfo.InvariantCulture)} ms"
            : "IDLE";

        float heroPx = Math.Clamp(Math.Min(mainArea.Width * 0.22f, mainArea.Height * 0.36f), 54f, 128f);
        using var heroFont = new Font("Segoe UI", heroPx, FontStyle.Bold, GraphicsUnit.Pixel);
        using var subFont = new Font("Segoe UI", Px(14f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var lblFont = new Font("Segoe UI", Px(12f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var valFont = new Font("Segoe UI", Px(18f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var mutedBrush = new SolidBrush(Color.FromArgb(135, 148, 168));
        using var accentBrush = new SolidBrush(palette.Primary);
        using var secBrush = new SolidBrush(palette.Secondary);
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        int heroBlockH = (int)(heroPx + 42);
        int heroTop = mainArea.Top + Math.Max(12, (mainArea.Height - heroBlockH - 96) / 2);

        g.DrawString("FPS", lblFont, mutedBrush, new RectangleF(mainArea.Left, heroTop, mainArea.Width, 18), sfCenter);
        g.DrawString(fpsStr, heroFont, _metrics.Fps.HasValue ? accentBrush : mutedBrush,
            new RectangleF(mainArea.Left, heroTop + 16, mainArea.Width, heroPx + 10), sfCenter);
        g.DrawString(ftStr, subFont, mutedBrush, new RectangleF(mainArea.Left, heroTop + heroPx + 24, mainArea.Width, 20), sfCenter);

        int lineY = heroTop + heroBlockH + 14;
        int lineW = Math.Min(560, mainArea.Width - 40);
        int lineX = mainArea.Left + (mainArea.Width - lineW) / 2;
        using (var divPen = new Pen(Color.FromArgb(30, 255, 255, 255), 1f))
        {
            g.DrawLine(divPen, lineX, lineY, lineX + lineW, lineY);
        }

        int statsY = lineY + 18;
        bool igpuNoTemp = _metrics.IsIntegratedGpu && !_metrics.GpuTempC.HasValue;
        string gpuLabel = igpuNoTemp ? "iGPU LOAD" : "GPU TEMP / LOAD";
        string gpuLoad = _metrics.GpuUsagePct.HasValue ? $"{Math.Round(_metrics.GpuUsagePct.Value):0}%" : "--%";
        string gpuVal = igpuNoTemp
            ? gpuLoad
            : $"{(_metrics.GpuTempC.HasValue ? $"{Math.Round(_metrics.GpuTempC.Value):0}\u00B0C" : "--\u00B0C")}  \u00B7  {gpuLoad}";

        string cpuTemp = _metrics.CpuTempC.HasValue ? $"{Math.Round(_metrics.CpuTempC.Value):0}\u00B0C" : "--\u00B0C";
        string cpuLoad = _metrics.CpuUsagePct.HasValue ? $"{Math.Round(_metrics.CpuUsagePct.Value):0}%" : "--%";
        string cpuVal = $"{cpuTemp}  \u00B7  {cpuLoad}";

        string ramVal = _metrics.RamUsedGb.HasValue
            ? $"{_metrics.RamUsedGb.Value.ToString("0.0", CultureInfo.InvariantCulture)} GB  \u00B7  {(_metrics.RamUsagePct.HasValue ? $"{Math.Round(_metrics.RamUsagePct.Value):0}%" : "--%")}"
            : "-- GB";

        int blockW = portrait ? mainArea.Width : Math.Min(760, mainArea.Width - 32);
        int startX = portrait ? mainArea.Left : mainArea.Left + (mainArea.Width - blockW) / 2;
        int colW = blockW / 3;
        DrawMinimalStatCell(g, new Rectangle(startX, statsY, colW, 64), gpuLabel, gpuVal, lblFont, valFont, accentBrush);
        DrawMinimalStatCell(g, new Rectangle(startX + colW, statsY, colW, 64), "CPU TEMP / LOAD", cpuVal, lblFont, valFont, secBrush);
        DrawMinimalStatCell(g, new Rectangle(startX + colW * 2, statsY, blockW - colW * 2, 64), "MEMORY", ramVal, lblFont, valFont, TextMainBrush);

        if (_settings.WidgetSpotifyEnabled)
        {
            int barW = Math.Min(720, area.Width);
            int barX = area.Left + (area.Width - barW) / 2;
            DrawSpotifyDeck(g, new Rectangle(barX, area.Bottom - spotifyH, barW, spotifyH), palette);
        }
    }

    private static void DrawMinimalStatCell(Graphics g, Rectangle r, string label, string value, Font lblFont, Font valFont, Brush valBrush)
    {
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var muted = new SolidBrush(Color.FromArgb(130, 144, 164));
        ResponsiveText.Draw(g, label, lblFont, muted, new RectangleF(r.Left, r.Top, r.Width, 20), sf);
        ResponsiveText.Draw(g, value.Trim(), valFont, valBrush, new RectangleF(r.Left, r.Top + 22, r.Width, 30), sf);
    }

    // =========================================================================
    // SETTINGS VIEW
    // =========================================================================
    private void DrawSidebarSettings(Graphics g, Rectangle area, DashboardPalette palette)
    {
        bool compact = area.Width < (int)Px(760);
        string[] navItems = compact
            ? ["Theme", "Cards", "HUD", "Games", "Updates", "PC"]
            : ["Appearance", "Dashboard", "HUD", "Gaming", "Updates", "PC Activity"];
        int tabHeight = (int)Px(38);
        DrawUnderlineTabs(g, new Rectangle(area.Left, area.Top, area.Width, tabHeight),
            palette.Primary, navItems, _settingsSection, idx =>
            {
                _settingsSection = idx;
                _settingsScroll = 0;
                _themeDropdownOpen = false;
                Invalidate();
            });
        var bodyRect = new Rectangle(area.Left, area.Top + tabHeight + (int)Px(8),
            area.Width, Math.Max(1, area.Height - tabHeight - (int)Px(8)));

        DrawCardSurface(g, bodyRect, palette.CardBg, Color.FromArgb(28, 34, 46));
        _settingsBodyRect = bodyRect;
        _settingsScroll = Math.Clamp(_settingsScroll, 0, Math.Max(0, _settingsMaxScroll));

        int maxContentW = Math.Min(880, bodyRect.Width - 44);
        int x = bodyRect.Left + (bodyRect.Width - maxContentW) / 2;
        int startY = bodyRect.Top + 20;
        int y = startY - _settingsScroll;
        int w = maxContentW;

        var clipRect = new Rectangle(bodyRect.Left + 2, bodyRect.Top + 4, bodyRect.Width - 4, bodyRect.Height - 8);
        using Region oldClip = g.Clip.Clone();
        g.SetClip(clipRect, CombineMode.Intersect);

        int endY = _settingsSection switch
        {
            0 => DrawAppearanceSection(g, x, y, w, palette),
            1 => DrawWidgetsSection(g, x, y, w, palette),
            2 => DrawIngameSection(g, x, y, w, bodyRect.Bottom, palette),
            3 => DrawIntegrationsSection(g, x, y, w, palette),
            4 => DrawPerformanceSection(g, x, y, w, palette),
            5 => DrawPcActivitySection(g, x, y, w, palette),
            _ => y
        };

        g.Clip = oldClip;

        int contentH = (endY - y);
        _settingsMaxScroll = Math.Max(0, contentH - (bodyRect.Height - 28));
        if (_settingsScroll > _settingsMaxScroll) _settingsScroll = _settingsMaxScroll;

        if (_settingsMaxScroll > 0)
        {
            int trackH = Math.Max(40, bodyRect.Height - 24);
            int thumbH = Math.Max(28, (int)(trackH * (bodyRect.Height / (float)(contentH + 28))));
            int thumbY = bodyRect.Top + 12 + (int)((trackH - thumbH) * (_settingsScroll / (float)_settingsMaxScroll));
            using var sbBg = new SolidBrush(GlassSurface(35, 32));
            using var sbPath = CreateRoundedRect(new RectangleF(bodyRect.Right - 9, thumbY, 4, thumbH), 2f);
            g.FillPath(sbBg, sbPath);
        }
    }

    private string[] _processRows = ["Select Refresh to sample running processes."];
    private bool _processSampling;

    private async void RefreshPcActivity()
    {
        if (_processSampling) return;
        _processSampling = true;
        _processRows = ["Sampling CPU activity for two seconds..."];
        Invalidate();
        try
        {
            _processRows = await Task.Run(async () =>
            {
                static Dictionary<int, (string Name, TimeSpan Cpu, long Memory)> Sample()
                {
                    var result = new Dictionary<int, (string, TimeSpan, long)>();
                    foreach (var process in System.Diagnostics.Process.GetProcesses())
                    {
                        using (process)
                        {
                            try { result[process.Id] = (process.ProcessName, process.TotalProcessorTime, process.WorkingSet64); }
                            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                        }
                    }
                    return result;
                }
                var before = Sample();
                var timer = System.Diagnostics.Stopwatch.StartNew();
                await Task.Delay(2000);
                var after = Sample();
                double elapsed = Math.Max(.001, timer.Elapsed.TotalSeconds);
                var entries = after.Select(pair =>
                {
                    double cpu = before.TryGetValue(pair.Key, out var old) && old.Name == pair.Value.Name
                        ? Math.Clamp((pair.Value.Cpu - old.Cpu).TotalSeconds / elapsed / Environment.ProcessorCount * 100, 0, 100) : 0;
                    return (pair.Value.Name, Cpu: cpu, Memory: pair.Value.Memory);
                }).ToArray();
                string[] cpuRows = entries.OrderByDescending(p => p.Cpu).Take(5)
                    .Select(p => $"{p.Name}  •  {p.Cpu:0.0}% CPU  •  {p.Memory / 1048576d:0} MB RAM").ToArray();
                string[] memoryRows = entries.OrderByDescending(p => p.Memory).Take(5)
                    .Select(p => $"{p.Name}  •  {p.Memory / 1048576d:0} MB RAM  •  {p.Cpu:0.0}% CPU").ToArray();
                return new[] { "Highest CPU usage" }.Concat(cpuRows).Concat(new[] { "Highest memory usage" }).Concat(memoryRows).ToArray();
            });
        }
        catch (Exception ex) { _processRows = ["Could not sample processes: " + ex.Message]; }
        finally { _processSampling = false; if (!IsDisposed) Invalidate(); }
    }

    private int DrawPcActivitySection(Graphics g, int x, int y, int w, DashboardPalette palette)
    {
        DrawSectionTitle(g, x, y, "PC ACTIVITY", palette.Primary);
        y += (int)Px(32);
        DrawSettingRowHeader(g, x, y, Math.Max(1, w - (int)Px(160)),
            "What is using resources?", "Samples CPU over two seconds and shows current process memory.");
        DrawActionLink(g, new Rectangle(x + w - (int)Px(145), y, (int)Px(145), (int)Px(30)),
            _processSampling ? "Sampling..." : "Refresh", palette.Primary, false, RefreshPcActivity);
        y += (int)Px(50);
        foreach (string row in _processRows)
        {
            using var font = new Font("Segoe UI", Px(12.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(TextMainColor);
            ResponsiveText.Draw(g, row, font, brush, new RectangleF(x, y, w, Px(22)));
            y += (int)Px(26);
        }
        DrawSettingRowHeader(g, x, y + (int)Px(8), w, "Reading these numbers",
            "High usage can be normal while gaming. CPU is a share of total processor capacity.");
        return y + (int)Px(56);
    }

    private int DrawIntegrationsSection(Graphics g, int x, int y, int w, DashboardPalette palette)
    {
        bool stacked = w < 580;
        DrawSectionTitle(g, x, y, "GAMEPLAY, CROSSHAIR & PERFORMANCE", palette.Primary);
        int rowStep = (int)Px(48);
        y += (int)Px(30);

        DrawSettingRowHeader(g, x, y, stacked ? w : w - 260, "Game Detection Mode", "Attaches strictly to games, never browsers/desktop");
        DrawUnderlineTabs(g, new Rectangle(stacked ? x : x + w - 250, stacked ? y + (int)Px(34) : y + 2, 250, 26), palette.Primary, ["Auto", "Strict", "Always"], (int)_settings.ActivationMode, idx =>
        {
            _settings.ActivationMode = (OverlayActivationMode)idx;
            ApplyThemeChange();
        });
        y += stacked ? (int)Px(68) : rowStep;

        DrawSettingRowHeader(g, x, y, stacked ? w : w - 260, "Sensor Refresh Rate", "Lower frequency reduces CPU usage");
        int perfIdx = _settings.RefreshIntervalMs <= 500 ? 0 : (_settings.RefreshIntervalMs <= 1000 ? 1 : 2);
        DrawUnderlineTabs(g, new Rectangle(stacked ? x : x + w - 250, stacked ? y + (int)Px(34) : y + 2, 250, 26), palette.Secondary, ["0.5s Fast", "1.0s Bal", "2.0s Eco"], perfIdx, idx =>
        {
            _settings.RefreshIntervalMs = idx switch { 0 => 500, 1 => 1000, _ => 2000 };
            ApplyThemeChange();
        });
        y += stacked ? (int)Px(68) : rowStep;

        DrawSettingRowHeader(g, x, y, w - 144, "Custom Game Whitelist", "Add any .exe (e.g. Fortnite, Valorant)");
        DrawActionLink(g, new Rectangle(x + w - 130, y + 2, 130, 28), "+ Add Game (.exe)", palette.Primary, true, () => AddCustomGameRequested?.Invoke());
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Safe Anti-Cheat Mode (No Kernel Driver)", "Disables kernel sensors on next launch (Windows/NVSMI APIs only)", _settings.SafeAntiCheatMode, palette.Primary, () =>
        {
            _settings.SafeAntiCheatMode = !_settings.SafeAntiCheatMode;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Per-Game Overlay Profiles", "Remembers corner, color, and layout per game (.exe)", _settings.PerGameProfilesEnabled, palette.Primary, () =>
        {
            _settings.PerGameProfilesEnabled = !_settings.PerGameProfilesEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Auto High-Performance Power Plan", "Switches Windows power plan while playing and restores on exit", _settings.AutoPowerPlanEnabled, palette.Secondary, () =>
        {
            _settings.AutoPowerPlanEnabled = !_settings.AutoPowerPlanEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Auto Game-Boost (RAM & Background Priority)", "Trims browser/launcher RAM and throttles background helpers on game launch", _settings.AutoGameBoostEnabled, palette.Primary, () =>
        {
            _settings.AutoGameBoostEnabled = !_settings.AutoGameBoostEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Post-Game Match Recap Banner", "Shows Avg, 1%/0.1% Low, peak temps, and session delta when a game exits", _settings.ShowMatchRecapOnExit, palette.Secondary, () =>
        {
            _settings.ShowMatchRecapOnExit = !_settings.ShowMatchRecapOnExit;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawSectionTitle(g, x, y + 6, "HIPPHAIR", Color.FromArgb(_settings.CrosshairColorArgb));
        y += (int)Px(32);

        DrawToggleListRow(g, x, y, w, "Enable HippHair", "Show the custom center crosshair", _settings.CrosshairEnabled, Color.FromArgb(_settings.CrosshairColorArgb), () =>
        {
            _settings.CrosshairEnabled = !_settings.CrosshairEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        if (_settings.CrosshairEnabled)
        {
            int stW = (int)Px(220);
            int szW = (int)Px(74);
            int colW = (int)Px(84);
            int totalChW = stW + szW + colW + 14;
            bool chStack = w < totalChW + 150;
            DrawSettingRowHeader(g, x, y, chStack ? w : w - totalChW - 14, "Style, Length & Color", "Dot, Cross, Ring, Chevron, or Pro T-Shape");
            int chCtrlY = chStack ? y + (int)Px(34) : y + 2;
            int chRight = chStack ? x + Math.Min(w, totalChW) : x + w;
            DrawUnderlineTabs(g, new Rectangle(chRight - totalChW, chCtrlY, stW, 24), Color.FromArgb(_settings.CrosshairColorArgb),
                ["Dot", "Cross", "Ring", "^", "T"], (int)_settings.CrosshairStyle, idx =>
                {
                    _settings.CrosshairStyle = (CrosshairStyle)idx;
                    ApplyThemeChange();
                });
            int chSzIdx = _settings.CrosshairSizePx <= 8 ? 0 : (_settings.CrosshairSizePx <= 14 ? 1 : 2);
            DrawUnderlineTabs(g, new Rectangle(chRight - colW - szW - 6, chCtrlY, szW, 24), palette.Primary, ["S", "M", "L"], chSzIdx, idx =>
            {
                _settings.CrosshairSizePx = idx switch { 0 => 7, 1 => 12, _ => 18 };
                ApplyThemeChange();
            });
            DrawColorOrbRow(g, new Rectangle(chRight - colW, chCtrlY, colW, 28), "Color", Color.FromArgb(_settings.CrosshairColorArgb), c =>
            {
                _settings.CrosshairColorArgb = c.ToArgb();
                ApplyThemeChange();
            });
            y += chStack ? (int)Px(68) : rowStep;

            int gapW = (int)Px(116);
            int thkW = (int)Px(112);
            int optW = (int)Px(134);
            int totProW = gapW + thkW + optW + 14;
            bool proStack = w < totProW + 150;
            DrawSettingRowHeader(g, x, y, proStack ? w : w - totProW - 14, "Gap, Thickness, Dot & Outline", "Fine-tune center spacing, stroke, dot, and border");
            int proCtrlY = proStack ? y + (int)Px(34) : y + 2;
            int proRight = proStack ? x + Math.Min(w, totProW) : x + w;
            int gapIdx = _settings.CrosshairGapPx <= 1 ? 0 : (_settings.CrosshairGapPx <= 4 ? 1 : 2);
            DrawUnderlineTabs(g, new Rectangle(proRight - totProW, proCtrlY, gapW, 24), palette.Primary, ["G:0", "G:3", "G:6"], gapIdx, idx =>
            {
                _settings.CrosshairGapPx = idx switch { 0 => 0, 1 => 3, _ => 6 };
                ApplyThemeChange();
            });
            int thkIdx = _settings.CrosshairThicknessPx <= 1 ? 0 : (_settings.CrosshairThicknessPx == 2 ? 1 : 2);
            DrawUnderlineTabs(g, new Rectangle(proRight - optW - thkW - 6, proCtrlY, thkW, 24), palette.Secondary, ["1px", "2px", "3px"], thkIdx, idx =>
            {
                _settings.CrosshairThicknessPx = idx + 1;
                ApplyThemeChange();
            });
            DrawMiniSwitchGroup(g, proRight, proCtrlY,
            [
                ("Dot", _settings.CrosshairCenterDot, palette.Primary, () => { _settings.CrosshairCenterDot = !_settings.CrosshairCenterDot; ApplyThemeChange(); }),
                ("Border", _settings.CrosshairOutline, palette.Secondary, () => { _settings.CrosshairOutline = !_settings.CrosshairOutline; ApplyThemeChange(); })
            ]);
            y += proStack ? (int)Px(68) : rowStep;

            // Live Crosshair Preview Box + Copy/Import Share Code
            var pvBox = new Rectangle(x, y, 52, 42);
            DrawCardSurface(g, pvBox, Color.FromArgb(255, 10, 14, 22), Color.FromArgb(80, palette.Primary));
            CrosshairForm.DrawCrosshairGraphic(g, pvBox, _settings);

            bool codeFlash = Environment.TickCount64 < _crosshairCodeFlashUntilMs;
            string codeSub = codeFlash ? _crosshairFlashText : Services.CrosshairCodeHelper.ExportCode(_settings);
            DrawSettingRowHeader(g, x + 64, y + 2, Math.Max(100, w - 264), "Crosshair Share Code", codeSub);
            DrawActionLink(g, new Rectangle(x + w - 188, y + 7, 90, 26), "Copy Code", palette.Primary, false, () =>
            {
                try
                {
                    string code = Services.CrosshairCodeHelper.ExportCode(_settings);
                    Clipboard.SetText(code);
                    _crosshairFlashText = $"Copied: {code}";
                    _crosshairCodeFlashUntilMs = Environment.TickCount64 + 2000;
                    Services.AudioCueService.PlayClick(_settings.AudioFeedbackEnabled);
                    Invalidate();
                }
                catch { }
            });
            DrawActionLink(g, new Rectangle(x + w - 92, y + 7, 92, 26), "Import...", palette.Secondary, false, () =>
            {
                try
                {
                    string clip = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
                    if (Services.CrosshairCodeHelper.TryImportCode(clip, _settings))
                    {
                        _crosshairFlashText = "Imported from clipboard!";
                        _crosshairCodeFlashUntilMs = Environment.TickCount64 + 2200;
                        ApplyThemeChange();
                    }
                    else
                    {
                        _crosshairFlashText = "Copy valid HLX-... code first";
                        _crosshairCodeFlashUntilMs = Environment.TickCount64 + 2200;
                        Invalidate();
                    }
                }
                catch { }
            });
            y += (int)Px(54);

        }

        // Custom Hotkey Rebinder
        DrawSectionTitle(g, x, y + 4, "CUSTOM HOTKEY REBINDER", palette.Secondary);
        DrawActionLink(g, new Rectangle(x + w - 108, y - 2, 108, 24), "Reset Keys", palette.Secondary, false, () =>
        {
            _rebindingHotkeySlot = -1;
            Services.HotkeyHelper.ResetDefaults(_settings);
            ApplyThemeChange();
        });
        y += (int)Px(30);

        (int Slot, string Title, string Sub)[] hotkeys =
        [
            (0, "Toggle In-Game HUD", "Show or hide floating game overlay"),
            (1, "Capture Screenshot", "Saves PNG to Pictures\\HippoLay Captures"),
            (2, "Toggle Microphone Mute", "Mutes/unmutes default mic with chime"),
            (3, "Start / Pause Stopwatch", "In-game & Dashboard cooldown timer"),
            (4, "Cycle Overlay Color", "Switch between accent & clean white"),
            (5, "Move Overlay Corner", "Cycle screen corner clockwise"),
            (6, "Show / Hide Dashboard", "Toggle 2nd-screen studio window")
        ];

        int hkStep = (int)Px(42);
        foreach (var hk in hotkeys)
        {
            int slot = hk.Slot;
            bool waiting = _rebindingHotkeySlot == slot;
            string keyLabel = waiting ? "Press keys..." : Services.HotkeyHelper.Format(GetHotkeySlot(slot));
            DrawSettingRowHeader(g, x, y, Math.Max(120, w - 148), hk.Title, hk.Sub);
            DrawActionLink(g, new Rectangle(x + w - 138, y + 3, 138, 26), keyLabel,
                waiting ? palette.Secondary : palette.Primary, waiting, () =>
                {
                    _rebindingHotkeySlot = _rebindingHotkeySlot == slot ? -1 : slot;
                    Services.AudioCueService.PlayClick(_settings.AudioFeedbackEnabled);
                    Invalidate();
                });
            y += hkStep;
        }

        return y + 8;
    }

    private int GetHotkeySlot(int slot) => slot switch
    {
        0 => _settings.HotkeyToggleHud,
        1 => _settings.HotkeyScreenshot,
        2 => _settings.HotkeyMicMute,
        3 => _settings.HotkeyStopwatch,
        4 => _settings.HotkeyToggleColor,
        5 => _settings.HotkeyCycleCorner,
        6 => _settings.HotkeyToggleDashboard,
        _ => 0
    };

    private void AssignHotkeySlot(int slot, int packedKeys)
    {
        switch (slot)
        {
            case 0: _settings.HotkeyToggleHud = packedKeys; break;
            case 1: _settings.HotkeyScreenshot = packedKeys; break;
            case 2: _settings.HotkeyMicMute = packedKeys; break;
            case 3: _settings.HotkeyStopwatch = packedKeys; break;
            case 4: _settings.HotkeyToggleColor = packedKeys; break;
            case 5: _settings.HotkeyCycleCorner = packedKeys; break;
            case 6: _settings.HotkeyToggleDashboard = packedKeys; break;
        }
    }

    private void DrawSidebarNavItem(Graphics g, Rectangle rect, string label, Color accent, bool active, Action onClick)
    {
        _settingTips.Add((rect, "Open " + label + " settings"));
        _clickTargets.Add(new ClickTarget(rect, onClick));
        bool hovered = rect.Contains(_mousePos);

        if (active || hovered)
        {
            using var path = CreateRoundedRect(rect, 7f);
            using var bg = new SolidBrush(GlassSurface(active ? 28 : 14, active ? 22 : 12));
            g.FillPath(bg, path);
        }

        using var font = new Font("Segoe UI", Px(12.5f), active ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        using var txt = new SolidBrush(active || hovered ? TextMainColor : TextMutedColor);
        using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        ResponsiveText.Draw(g, label, font, txt, new RectangleF(rect.Left + Px(12), rect.Top, rect.Width - Px(20), rect.Height), sf);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint size, System.Text.StringBuilder value, uint flags);

    private void MatchWallpaperColor()
    {
        try
        {
            var path = new System.Text.StringBuilder(32768);
            if (!SystemParametersInfo(0x0073, (uint)path.Capacity, path, 0) || !File.Exists(path.ToString()))
                throw new InvalidOperationException("Windows did not provide a readable wallpaper image.");
            using var source = Image.FromFile(path.ToString());
            using var sample = new Bitmap(48, 48);
            using (Graphics graphics = Graphics.FromImage(sample))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(source, 0, 0, sample.Width, sample.Height);
            }
            var buckets = new Dictionary<int, (int Count, long R, long G, long B)>();
            for (int yy = 0; yy < sample.Height; yy++)
            for (int xx = 0; xx < sample.Width; xx++)
            {
                Color pixel = sample.GetPixel(xx, yy);
                if (pixel.GetBrightness() < .16f || pixel.GetBrightness() > .9f || pixel.GetSaturation() < .2f) continue;
                int key = (pixel.R / 32 << 6) | (pixel.G / 32 << 3) | pixel.B / 32;
                buckets.TryGetValue(key, out var bucket);
                buckets[key] = (bucket.Count + 1, bucket.R + pixel.R, bucket.G + pixel.G, bucket.B + pixel.B);
            }
            if (buckets.Count == 0) throw new InvalidOperationException("No suitable accent color was found in this wallpaper.");
            var best = buckets.Values.OrderByDescending(v => v.Count).First();
            var accent = Color.FromArgb((int)(best.R / best.Count), (int)(best.G / best.Count), (int)(best.B / best.Count));
            _settings.CustomPrimaryArgb = accent.ToArgb();
            _settings.DashboardTheme = DashboardThemePreset.Custom;
            ApplyThemeChange();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            MessageBox.Show(this, "Could not read the Windows wallpaper. Wallpaper Engine and slideshows may not expose an image. " + ex.Message,
                "Match wallpaper", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private int DrawAppearanceSection(Graphics g, int x, int y, int w, DashboardPalette palette)
    {
        DrawSectionTitle(g, x, y, "APPEARANCE & AUDIO", palette.Primary);
        y += (int)Px(32);

        DrawSettingRowHeader(g, x, y, w - 180, "Appearance Mode", "Switch between Dark Mode and Day Mode");
        DrawUnderlineTabs(g, new Rectangle(x + w - 160, y + 2, 160, 26), palette.Primary, ["Dark", "Day"], _settings.IsDayMode ? 1 : 0, idx =>
        {
            _settings.IsDayMode = idx == 1;
            ApplyThemeChange();
        });
        y += (int)Px(46);

        DrawSettingRowHeader(g, x, y, Math.Max(1, w - (int)Px(180)), "Wallpaper Color",
            "Pick an accent from the current Windows wallpaper");
        DrawActionLink(g, new Rectangle(x + w - (int)Px(170), y, (int)Px(170), (int)Px(30)),
            "Match Wallpaper", palette.Primary, false, MatchWallpaperColor);
        y += (int)Px(48);

        DrawSettingRowHeader(g, x, y, w, "Color Theme", "Applies to app, hardware icons, and taskbar logo");
        y += (int)Px(38);

        (DashboardThemePreset Preset, string Name, Color Swatch)[] presets =
        [
            (DashboardThemePreset.PorscheAcid, "Porsche Acid Green", Color.FromArgb(0x8B, 0xC5, 0x3F)),
            (DashboardThemePreset.McLarenPapaya, "McLaren Papaya", Color.FromArgb(0xFF, 0x80, 0x00)),
            (DashboardThemePreset.CyberCyan, "Cyber Cyan", Color.FromArgb(0x00, 0xE5, 0xFF)),
            (DashboardThemePreset.FerrariRosso, "Ferrari Rosso", Color.FromArgb(0xFF, 0x2A, 0x3C)),
            (DashboardThemePreset.AmethystNeon, "Amethyst Neon", Color.FromArgb(0xC0, 0x84, 0xFC)),
            (DashboardThemePreset.StealthWhite, "Stealth White", Color.FromArgb(0xF8, 0xFA, 0xFC)),
            (DashboardThemePreset.Recon, "Recon / Olive", Color.FromArgb(0xBE, 0xDB, 0x8A)),
            (DashboardThemePreset.Custom, "Custom Theme", Color.FromArgb(_settings.CustomPrimaryArgb))
        ];

        var activePreset = Array.Find(presets, p => p.Preset == _settings.DashboardTheme);
        if (string.IsNullOrEmpty(activePreset.Name)) activePreset = presets[0];

        var ddRect = new Rectangle(x, y, w, 34);
        DrawDropdownBox(g, ddRect, activePreset.Name, activePreset.Swatch, _themeDropdownOpen, () =>
        {
            _themeDropdownOpen = !_themeDropdownOpen;
            Invalidate();
        });
        y += (int)Px(48);

        DrawSettingRowHeader(g, x, y, w, "Custom Palette", "Click any color orb to customize");
        y += (int)Px(36);

        int swW = (w - 18) / 4;
        DrawColorOrbRow(g, new Rectangle(x, y, swW, 28), "Primary", Color.FromArgb(_settings.CustomPrimaryArgb), c => { _settings.CustomPrimaryArgb = c.ToArgb(); _settings.DashboardTheme = DashboardThemePreset.Custom; ApplyThemeChange(); });
        DrawColorOrbRow(g, new Rectangle(x + swW + 6, y, swW, 28), "Secondary", Color.FromArgb(_settings.CustomSecondaryArgb), c => { _settings.CustomSecondaryArgb = c.ToArgb(); _settings.DashboardTheme = DashboardThemePreset.Custom; ApplyThemeChange(); });
        DrawColorOrbRow(g, new Rectangle(x + (swW + 6) * 2, y, swW, 28), "Backdrop", Color.FromArgb(_settings.CustomBgArgb), c => { _settings.CustomBgArgb = c.ToArgb(); _settings.DashboardTheme = DashboardThemePreset.Custom; ApplyThemeChange(); });
        DrawColorOrbRow(g, new Rectangle(x + (swW + 6) * 3, y, swW, 28), "Card", Color.FromArgb(_settings.CustomCardArgb), c => { _settings.CustomCardArgb = c.ToArgb(); _settings.DashboardTheme = DashboardThemePreset.Custom; ApplyThemeChange(); });
        y += (int)Px(44);

        DrawToggleListRow(g, x, y, w, "Smooth Gauge & Vinyl Animations", "Smoothly interpolates rings, arcs, LED bars, and Spotify vinyl (disable for instant zero-CPU snap)", _settings.SmoothAnimationsEnabled, palette.Primary, () =>
        {
            _settings.SmoothAnimationsEnabled = !_settings.SmoothAnimationsEnabled;
            ApplyThemeChange();
        });
        y += (int)Px(48);

        DrawToggleListRow(g, x, y, w, "Sound Cues", "Enable or disable HippoLay clicks, alerts and notification sounds", _settings.AudioFeedbackEnabled, palette.Secondary, () =>
        {
            _settings.AudioFeedbackEnabled = !_settings.AudioFeedbackEnabled;
            Services.AudioCueService.SetEnabled(_settings.AudioFeedbackEnabled);
            ApplyThemeChange();
        });
        y += (int)Px(48);

        DrawToggleListRow(g, x, y, w, "Always-On-Top (Pin Window)", "Keep HippoLay Dashboard above other windows", TopMost, palette.Primary, () =>
        {
            TopMost = !TopMost;
            Invalidate();
        });
        y += (int)Px(48);

        DrawToggleListRow(g, x, y, w, "Auto-Minimize on Game Launch", "Hides Dashboard while playing and restores when game exits", _settings.AutoMinimizeOnGame, palette.Secondary, () =>
        {
            _settings.AutoMinimizeOnGame = !_settings.AutoMinimizeOnGame;
            ApplyThemeChange();
        });
        y += (int)Px(50);

        if (_themeDropdownOpen)
        {
            DrawDropdownList(g, ddRect, presets, _settings.DashboardTheme, preset =>
            {
                _settings.DashboardTheme = preset;
                _themeDropdownOpen = false;
                ApplyThemeChange();
            });
        }
        return y;
    }

    private int DrawWidgetsSection(Graphics g, int x, int y, int w, DashboardPalette palette)
    {
        DrawSectionTitle(g, x, y, "DASHBOARD CARDS", palette.Primary);
        int rowStep = (int)Px(48);
        y += (int)Px(32);

        DrawToggleListRow(g, x, y, w, "Show Spotify / Music", "Show or hide the music and audio panel on the dashboard", _settings.WidgetSpotifyEnabled, Color.FromArgb(255, 0x1D, 0xB9, 0x54), () =>
        {
            _settings.WidgetSpotifyEnabled = !_settings.WidgetSpotifyEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Show Active Target", "Show or hide the active application panel", _settings.WidgetActiveAppEnabled, palette.Primary, () =>
        {
            _settings.WidgetActiveAppEnabled = !_settings.WidgetActiveAppEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Show Clock", "Show or hide the clock and uptime panel", _settings.WidgetClockEnabled, palette.Primary, () =>
        {
            _settings.WidgetClockEnabled = !_settings.WidgetClockEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        bool mStack = w < 560;
        DrawSettingRowHeader(g, x, y, mStack ? w : w - 270, "Main Telemetry Cards", "Choose which hardware cards appear on Dashboard");
        DrawMiniSwitchGroup(g, mStack ? x + Math.Min(w, 260) : x + w, mStack ? y + (int)Px(34) : y + 2,
        [
            ("FPS", _settings.DashboardShowFpsCard, palette.Primary, () => { _settings.DashboardShowFpsCard = !_settings.DashboardShowFpsCard; ApplyThemeChange(); }),
            ("GPU", _settings.DashboardShowGpuCard, palette.Primary, () => { _settings.DashboardShowGpuCard = !_settings.DashboardShowGpuCard; ApplyThemeChange(); }),
            ("CPU", _settings.DashboardShowCpuCard, palette.Primary, () => { _settings.DashboardShowCpuCard = !_settings.DashboardShowCpuCard; ApplyThemeChange(); }),
            ("RAM", _settings.DashboardShowRamCard, palette.Secondary, () => { _settings.DashboardShowRamCard = !_settings.DashboardShowRamCard; ApplyThemeChange(); })
        ]);
        y += mStack ? (int)Px(68) : rowStep;

        EnsureValidCardOrder();
        bool ordStack = w < 560;
        DrawSettingRowHeader(g, x, y, ordStack ? w : w - 270, "Bento Card Order (Drag or Click)", "Click a slot to shift right, or drag cards on Dashboard");
        int ordY = ordStack ? y + (int)Px(34) : y + 2;
        int ordW = Math.Min(260, w);
        int ordLeft = ordStack ? x : x + w - ordW;
        int chipW = (ordW - 18) / 4;
        string[] cardNames = ["FPS", "GPU", "CPU", "RAM"];
        for (int i = 0; i < 4; i++)
        {
            int pos = i;
            int cid = _settings.DashboardCardOrder[pos];
            DrawActionLink(g, new Rectangle(ordLeft + pos * (chipW + 6), ordY, chipW, 24),
                $"{pos + 1}.{cardNames[cid]}", pos == 0 ? palette.Primary : palette.Secondary, pos == 0, () =>
                {
                    int nextPos = (pos + 1) % 4;
                    (_settings.DashboardCardOrder[pos], _settings.DashboardCardOrder[nextPos]) =
                        (_settings.DashboardCardOrder[nextPos], _settings.DashboardCardOrder[pos]);
                    ApplyThemeChange();
                });
        }
        y += ordStack ? (int)Px(68) : rowStep;

        DrawToggleListRow(g, x, y, w, "Mini-Bar Dock Mode", "Morphs window into a sleek 56px horizontal top/bottom telemetry bar", _settings.MiniBarDockMode, palette.Secondary, ToggleMiniBarDockMode);
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Network Throughput Widget", "Live \u2193/\u2191 Mbps bandwidth readout", _settings.WidgetNetworkEnabled, palette.Secondary, () =>
        {
            _settings.WidgetNetworkEnabled = !_settings.WidgetNetworkEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "SSD Space & Temperature Widget", "System drive free GB and NVMe/SSD temp (15s poll)", _settings.WidgetStorageEnabled, palette.Primary, () =>
        {
            _settings.WidgetStorageEnabled = !_settings.WidgetStorageEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "FPS 1% Low / Min / Avg / Max", "Tracks session frame-rate stability", _settings.WidgetFpsStatsEnabled, palette.Primary, () =>
        {
            _settings.WidgetFpsStatsEnabled = !_settings.WidgetFpsStatsEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Live FPS Sparkline", "Real-time frame-rate waveform inside FPS card", _settings.DashboardShowTrace, palette.Secondary, () =>
        {
            _settings.DashboardShowTrace = !_settings.DashboardShowTrace;
            ApplyThemeChange();
        });
        y += rowStep;

        int uW = (int)Px(92);
        int capW = (int)Px(156);
        int totW = uW + capW + 10;
        bool uStack = w < totW + 180;
        DrawSettingRowHeader(g, x, y, uStack ? w : w - totW - 14, "Temp Unit & FPS Target", "Display \u00B0C/\u00B0F and sparkline reference cap");
        int uCtrlY = uStack ? y + (int)Px(34) : y + 2;
        int uRight = uStack ? x + Math.Min(w, totW) : x + w;
        DrawUnderlineTabs(g, new Rectangle(uRight - totW, uCtrlY, uW, 24), palette.Primary, ["\u00B0C", "\u00B0F"], _settings.UseFahrenheit ? 1 : 0, idx =>
        {
            _settings.UseFahrenheit = idx == 1;
            ApplyThemeChange();
        });
        int capIdx = _settings.FpsTargetCap <= 75 ? 0 : (_settings.FpsTargetCap <= 160 ? 1 : 2);
        DrawUnderlineTabs(g, new Rectangle(uRight - capW, uCtrlY, capW, 24), palette.Secondary, ["60", "144", "240"], capIdx, idx =>
        {
            _settings.FpsTargetCap = idx switch { 0 => 60, 1 => 144, _ => 240 };
            ApplyThemeChange();
        });
        return y + (uStack ? (int)Px(68) : rowStep);
    }

    private int DrawIngameSection(Graphics g, int x, int y, int w, int maxBottom, DashboardPalette palette)
    {
        DrawSectionTitle(g, x, y, "IN-GAME OVERLAY", palette.Primary);
        int rowStep = (int)Px(46);
        int stackStep = (int)Px(66);
        int tabH = (int)Px(24);
        y += (int)Px(28);

        DrawToggleListRow(g, x, y, w, "Show In-Game Overlay", "Floating transparent HUD attached strictly to games", _settings.Visible, palette.Primary, () =>
        {
            _settings.Visible = !_settings.Visible;
            ApplyThemeChange();
        });
        y += rowStep;

        // Put exact placement near the top of HUD settings, not below the long metrics list.
        int placeW = Math.Min(w, (int)Px(170));
        bool placeStack = w < placeW + 220;
        DrawSettingRowHeader(g, x, y, placeStack ? w : w - placeW - 12, "HUD position",
            _settings.UseCustomHudPosition ? $"Custom: X {_settings.HudOffsetX}px  Y {_settings.HudOffsetY}px" : "Choose a corner or drag the HUD on your screen");
        DrawActionLink(g, new Rectangle(placeStack ? x : x + w - placeW,
            placeStack ? y + (int)Px(32) : y + 2, placeW, (int)Px(30)),
            "Place on screen", palette.Primary, true, () => PlaceHudRequested?.Invoke());
        y += placeStack ? stackStep + (int)Px(6) : rowStep;

        DrawActionLink(g, new Rectangle(x, y + 2, Math.Min(w, (int)Px(220)), (int)Px(30)),
            "Advanced HUD Designer", palette.Primary, true, () => HudDesignerRequested?.Invoke());
        y += rowStep;

        int colorTabsW = (int)Px(240);
        bool colStack = w < colorTabsW + 170;
        DrawSettingRowHeader(g, x, y, colStack ? w : w - colorTabsW - 14, "Overlay Color", "Text color over games");
        DrawUnderlineTabs(g, new Rectangle(colStack ? x : x + w - colorTabsW, colStack ? y + (int)Px(34) : y + 2, colorTabsW, tabH), _settings.ResolveTextColor(),
            ["Steam", "Neon", "Cyan", "White"],
            (int)_settings.ColorTheme,
            idx =>
            {
                _settings.ColorTheme = (OverlayColorTheme)idx;
                if (_settings.ColorTheme != OverlayColorTheme.CleanWhite) _settings.LastAccentTheme = _settings.ColorTheme;
                ApplyThemeChange();
            });
        y += colStack ? stackStep : rowStep;

        int layW = (int)Px(110);
        int szW = (int)Px(98);
        int bgW = (int)Px(112);
        int totalLayW = layW + szW + bgW + 16;
        bool layStack = w < totalLayW + 170;
        DrawSettingRowHeader(g, x, y, layStack ? w : w - totalLayW - 14, "Layout, Size & Backdrop", "Click preview corners below to move overlay");
        int layCtrlY = layStack ? y + (int)Px(34) : y + 2;
        int layRight = layStack ? x + Math.Min(w, totalLayW) : x + w;
        DrawUnderlineTabs(g, new Rectangle(layRight - totalLayW, layCtrlY, layW, tabH), palette.Secondary, ["Stack", "Bar"], _settings.LayoutMode == OverlayLayoutMode.MultiLine ? 0 : 1, idx =>
        {
            _settings.LayoutMode = idx == 0 ? OverlayLayoutMode.MultiLine : OverlayLayoutMode.SingleLine;
            ApplyThemeChange();
        });
        int szIdx = _settings.FontSizePt <= 9.8f ? 0 : (_settings.FontSizePt <= 12.2f ? 1 : 2);
        DrawUnderlineTabs(g, new Rectangle(layRight - bgW - szW - 8, layCtrlY, szW, tabH), palette.Primary, ["S", "M", "L"], szIdx, idx =>
        {
            _settings.FontSizePt = idx switch { 0 => 9.5f, 1 => 11f, _ => 14f };
            ApplyThemeChange();
        });
        DrawUnderlineTabs(g, new Rectangle(layRight - bgW, layCtrlY, bgW, tabH), palette.Secondary, ["Clear", "Pill"], _settings.OverlayPillBackground ? 1 : 0, idx =>
        {
            _settings.OverlayPillBackground = idx == 1;
            ApplyThemeChange();
        });
        y += layStack ? stackStep : rowStep;

        bool metStack = w < 640;
        DrawSettingRowHeader(g, x, y, metStack ? w : Math.Max(140, w - 430), "Core HUD Metrics", "FPS, 1%/0.1% Lows, live frametime graph, temps & RAM");
        DrawMiniSwitchGroup(g, metStack ? x + Math.Min(w, 415) : x + w, metStack ? y + (int)Px(34) : y + 2,
        [
            ("FPS", _settings.ShowFps, palette.Primary, () => { _settings.ShowFps = !_settings.ShowFps; ApplyThemeChange(); }),
            ("1%", _settings.ShowOnePctLowInOverlay, palette.Secondary, () => { _settings.ShowOnePctLowInOverlay = !_settings.ShowOnePctLowInOverlay; ApplyThemeChange(); }),
            ("0.1%", _settings.ShowPointOnePctLowInOverlay, palette.Secondary, () => { _settings.ShowPointOnePctLowInOverlay = !_settings.ShowPointOnePctLowInOverlay; ApplyThemeChange(); }),
            ("Graph", _settings.ShowOverlayFrameGraph, palette.Primary, () => { _settings.ShowOverlayFrameGraph = !_settings.ShowOverlayFrameGraph; ApplyThemeChange(); }),
            ("GPU", _settings.ShowGpu, palette.Primary, () => { _settings.ShowGpu = !_settings.ShowGpu; ApplyThemeChange(); }),
            ("CPU", _settings.ShowCpu, palette.Primary, () => { _settings.ShowCpu = !_settings.ShowCpu; ApplyThemeChange(); }),
            ("RAM", _settings.ShowRam, palette.Primary, () => { _settings.ShowRam = !_settings.ShowRam; ApplyThemeChange(); })
        ]);
        y += metStack ? stackStep : rowStep;

        DrawSettingRowHeader(g, x, y, metStack ? w : Math.Max(140, w - 430), "Pro HUD Extras", "VRAM, Watts, frame ms, network, clock, timer & mic mute");
        DrawMiniSwitchGroup(g, metStack ? x + Math.Min(w, 415) : x + w, metStack ? y + (int)Px(34) : y + 2,
        [
            ("VRAM", _settings.ShowVramInOverlay, palette.Primary, () => { _settings.ShowVramInOverlay = !_settings.ShowVramInOverlay; ApplyThemeChange(); }),
            ("PWR", _settings.ShowPowerInOverlay, palette.Primary, () => { _settings.ShowPowerInOverlay = !_settings.ShowPowerInOverlay; ApplyThemeChange(); }),
            ("ms", _settings.ShowFrameTimeInOverlay, palette.Secondary, () => { _settings.ShowFrameTimeInOverlay = !_settings.ShowFrameTimeInOverlay; ApplyThemeChange(); }),
            ("Net", _settings.ShowNetworkInOverlay, palette.Secondary, () => { _settings.ShowNetworkInOverlay = !_settings.ShowNetworkInOverlay; ApplyThemeChange(); }),
            ("Time", _settings.ShowClockInOverlay, palette.Secondary, () => { _settings.ShowClockInOverlay = !_settings.ShowClockInOverlay; ApplyThemeChange(); }),
            ("Tmr", _settings.ShowStopwatchInOverlay, palette.Primary, () => { _settings.ShowStopwatchInOverlay = !_settings.ShowStopwatchInOverlay; ApplyThemeChange(); }),
            ("Mic", _settings.ShowMicMuteInOverlay, palette.Secondary, () => { _settings.ShowMicMuteInOverlay = !_settings.ShowMicMuteInOverlay; ApplyThemeChange(); })
        ]);
        y += metStack ? stackStep : rowStep;

        int fntW = (int)Px(176);
        int opW = (int)Px(116);
        int ramW = (int)Px(118);
        int totalFntW = fntW + opW + ramW + 16;
        bool fntStack = w < totalFntW + 170;
        DrawSettingRowHeader(g, x, y, fntStack ? w : w - totalFntW - 14, "Font, Opacity & RAM", "Typography (Arial / Consolas Mono / Segoe), alpha & memory");
        int fntCtrlY = fntStack ? y + (int)Px(34) : y + 2;
        int fntRight = fntStack ? x + Math.Min(w, totalFntW) : x + w;
        int fontIdx = _settings.FontFamily.Equals("Arial", StringComparison.OrdinalIgnoreCase) ? 0
            : (_settings.FontFamily.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase) ? 2 : 1);
        DrawUnderlineTabs(g, new Rectangle(fntRight - totalFntW, fntCtrlY, fntW, tabH), palette.Primary, ["Arial", "Mono", "Segoe"], fontIdx, idx =>
        {
            _settings.FontFamily = idx switch { 0 => "Arial", 2 => "Segoe UI", _ => "Consolas" };
            ApplyThemeChange();
        });
        int opIdx = _settings.Opacity <= 190 ? 0 : (_settings.Opacity <= 230 ? 1 : 2);
        DrawUnderlineTabs(g, new Rectangle(fntRight - ramW - opW - 8, fntCtrlY, opW, tabH), palette.Primary, ["70%", "85%", "100%"], opIdx, idx =>
        {
            _settings.Opacity = idx switch { 0 => 178, 1 => 217, _ => 255 };
            ApplyThemeChange();
        });
        DrawUnderlineTabs(g, new Rectangle(fntRight - ramW, fntCtrlY, ramW, tabH), palette.Secondary, ["GB", "%", "Both"], (int)_settings.RamFormat, idx =>
        {
            _settings.RamFormat = (RamDisplayFormat)idx;
            ApplyThemeChange();
        });
        y += fntStack ? stackStep : rowStep;

        int mW = (int)Px(162);
        int oW = (int)Px(128);
        int totMoW = mW + oW + 10;
        bool moStack = w < totMoW + 170;
        DrawSettingRowHeader(g, x, y, moStack ? w : w - totMoW - 14, "Edge Margin & Text Outline", "Corner padding and readability border");
        int moCtrlY = moStack ? y + (int)Px(34) : y + 2;
        int moRight = moStack ? x + Math.Min(w, totMoW) : x + w;
        int mIdx = _settings.MarginPx <= 8 ? 0 : (_settings.MarginPx <= 16 ? 1 : 2);
        DrawUnderlineTabs(g, new Rectangle(moRight - totMoW, moCtrlY, mW, tabH), palette.Primary, ["6px", "12px", "24px"], mIdx, idx =>
        {
            _settings.MarginPx = idx switch { 0 => 6, 1 => 12, _ => 24 };
            ApplyThemeChange();
        });
        DrawUnderlineTabs(g, new Rectangle(moRight - oW, moCtrlY, oW, tabH), palette.Secondary, ["Soft", "Outline"], _settings.OverlayTextOutline ? 1 : 0, idx =>
        {
            _settings.OverlayTextOutline = idx == 1;
            ApplyThemeChange();
        });
        y += moStack ? stackStep + 4 : (int)Px(50);

        DrawToggleListRow(g, x, y, w, "Ultrawide HUD Safe Area",
            "Keep HUD within the centre 16:9 region on wider screens", _settings.CenterHudOnUltrawide,
            palette.Primary, () => { _settings.CenterHudOnUltrawide = !_settings.CenterHudOnUltrawide; ApplyThemeChange(); });
        y += (int)Px(50);

        DrawSettingRowHeader(g, x, y, w, "HUD preview aspect", "Auto follows your active gaming display");
        y += (int)Px(35);
        int[] aspects = [0, 16, 21, 32];
        int aspectIndex = Math.Max(0, Array.IndexOf(aspects, _settings.HudPreviewAspect));
        DrawUnderlineTabs(g, new Rectangle(x, y, w, 30), palette.Primary,
            ["Auto", "16:9", "21:9", "32:9"], aspectIndex,
            idx => { _settings.HudPreviewAspect = aspects[idx]; ApplyThemeChange(); });
        y += (int)Px(42);

        int pvH = Math.Clamp(maxBottom - y - 14, 120, 185);
        DrawIngameScreenPreview(g, new Rectangle(x, y, w, pvH), palette);
        return y + pvH + 10;
    }

    private void DrawIngameScreenPreview(Graphics g, Rectangle rect, DashboardPalette palette)
    {
        DrawCardSurface(g, rect, Color.FromArgb(255, 7, 9, 14), Color.FromArgb(42, 255, 255, 255));

        Rectangle monitor = GameScreenBounds ?? Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        float aspect = _settings.HudPreviewAspect switch
        {
            16 => 16f / 9f, 21 => 21f / 9f, 32 => 32f / 9f,
            _ => Math.Clamp(monitor.Width / (float)Math.Max(1, monitor.Height), 0.5f, 5f)
        };
        int pad = 10;
        int maxW = rect.Width - pad * 2;
        int maxH = rect.Height - pad * 2;
        if (maxW < 30 || maxH < 30) return;
        int scrW = Math.Min(maxW, (int)(maxH * aspect));
        int scrH = Math.Max(1, (int)(scrW / aspect));
        if (scrH > maxH) { scrH = maxH; scrW = Math.Max(1, (int)(scrH * aspect)); }
        var scr = new Rectangle(rect.Left + (rect.Width - scrW) / 2, rect.Top + (rect.Height - scrH) / 2, scrW, scrH);

        using (var bgGrad = new LinearGradientBrush(scr, Color.FromArgb(255, 16, 24, 38), Color.FromArgb(255, 10, 14, 22), 90f))
        using (var scrPath = CreateRoundedRect(scr, 8f))
        {
            g.FillPath(bgGrad, scrPath);
            using var borderPen = new Pen(Color.FromArgb(70, palette.Primary), 1.2f);
            g.DrawPath(borderPen, scrPath);
        }

        // Subtle horizon + reticle so it reads like a live game viewport
        int cx = scr.Left + scr.Width / 2;
        int cy = scr.Top + scr.Height / 2;
        using (var guidePen = new Pen(Color.FromArgb(22, 255, 255, 255), 1f))
        {
            g.DrawLine(guidePen, scr.Left + 12, cy, scr.Right - 12, cy);
            g.DrawEllipse(guidePen, cx - 10, cy - 10, 20, 20);
        }

        using (var hintFont = new Font("Segoe UI", Math.Max(8f, scr.Height * 0.064f), FontStyle.Bold, GraphicsUnit.Pixel))
        using (var hintBrush = new SolidBrush(Color.FromArgb(65, 160, 178, 200)))
        {
            bool hudTop = _settings.Corner is OverlayCorner.TopLeft or OverlayCorner.TopRight;
            using var hintSf = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = hudTop ? StringAlignment.Far : StringAlignment.Near
            };
            var hintBox = new RectangleF(scr.Left + 8, scr.Top + 6, scr.Width - 16, scr.Height - 12);
            g.DrawString(_settings.UseCustomHudPosition ? "CUSTOM POSITION · CLICK A CORNER TO RESET" : "CLICK A CORNER OR PLACE ON SCREEN", hintFont, hintBrush, hintBox, hintSf);
        }

        // The physical screen remains visible; positioning follows the selected safe area.
        Rectangle hudScreen = scr;
        if (_settings.CenterHudOnUltrawide && aspect > 16f / 9f)
        {
            int safeW = Math.Min(scr.Width, (int)(scr.Height * 16f / 9f));
            hudScreen = new Rectangle(scr.Left + (scr.Width - safeW) / 2, scr.Top, safeW, scr.Height);
            using var safePen = new Pen(Color.FromArgb(140, palette.Primary), 1f) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(safePen, hudScreen);
        }
        scr = hudScreen;

        // 4 clickable corner hitboxes
        int hw = scr.Width / 2;
        int hh = scr.Height / 2;
        OverlayCorner[] corners = [OverlayCorner.TopLeft, OverlayCorner.TopRight, OverlayCorner.BottomRight, OverlayCorner.BottomLeft];
        Rectangle[] hitRects =
        [
            new Rectangle(scr.Left, scr.Top, hw, hh),
            new Rectangle(scr.Left + hw, scr.Top, scr.Width - hw, hh),
            new Rectangle(scr.Left + hw, scr.Top + hh, scr.Width - hw, scr.Height - hh),
            new Rectangle(scr.Left, scr.Top + hh, hw, scr.Height - hh)
        ];

        for (int i = 0; i < 4; i++)
        {
            OverlayCorner c = corners[i];
            Rectangle hr = hitRects[i];
            _clickTargets.Add(new ClickTarget(hr, () =>
            {
                _settings.Corner = c;
                _settings.UseCustomHudPosition = false;
                ApplyThemeChange();
            }));

            if ((!_settings.UseCustomHudPosition && _settings.Corner == c) || hr.Contains(_mousePos))
            {
                using var hoverPen = new Pen(Color.FromArgb(!_settings.UseCustomHudPosition && _settings.Corner == c ? 140 : 60, palette.Primary), 1f);
                g.DrawRectangle(hoverPen, hr.Left + 3, hr.Top + 3, hr.Width - 6, hr.Height - 6);
            }
        }

        // Render live-styled HUD counter in the exact selected corner
        string pvText = BuildIngamePreviewText();
        float pvPt = Math.Clamp(scr.Height * 0.088f, 8.5f, 12.5f);
        using var pvFont = new Font(_settings.FontFamily, pvPt, FontStyle.Bold, GraphicsUnit.Pixel);
        using var pvBrush = new SolidBrush(Color.FromArgb(_settings.Opacity, _settings.ResolveTextColor()));
        using var pvShadow = new SolidBrush(Color.FromArgb(Math.Min(210, (int)_settings.Opacity), 0, 0, 0));

        bool isRight = !_settings.UseCustomHudPosition && _settings.Corner is OverlayCorner.TopRight or OverlayCorner.BottomRight;
        bool isBottom = !_settings.UseCustomHudPosition && _settings.Corner is OverlayCorner.BottomLeft or OverlayCorner.BottomRight;
        using var pvSf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = isRight ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = isBottom ? StringAlignment.Far : StringAlignment.Near
        };

        var textBox = new RectangleF(scr.Left + 10, scr.Top + 8, scr.Width - 20, scr.Height - 16);
        if (_settings.UseCustomHudPosition)
        {
            Rectangle physical = HudPlacementGeometry.GetViewport(monitor, _settings.CenterHudOnUltrawide);
            SizeF measured = g.MeasureString(pvText, pvFont, Math.Max(1, (int)textBox.Width), pvSf);
            float boxW = Math.Min(textBox.Width, measured.Width + 3f);
            float boxH = Math.Min(textBox.Height, measured.Height + 2f + (_settings.ShowOverlayFrameGraph ? 15f : 0f));
            float px = scr.Left + Math.Clamp(_settings.HudOffsetX / (float)Math.Max(1, physical.Width), 0f, 1f) * scr.Width;
            float py = scr.Top + Math.Clamp(_settings.HudOffsetY / (float)Math.Max(1, physical.Height), 0f, 1f) * scr.Height;
            textBox = new RectangleF(Math.Clamp(px, scr.Left + 2, Math.Max(scr.Left + 2, scr.Right - boxW - 2)),
                Math.Clamp(py, scr.Top + 2, Math.Max(scr.Top + 2, scr.Bottom - boxH - 2)), boxW, boxH);
        }
        if (_settings.OverlayPillBackground)
        {
            SizeF sz = g.MeasureString(pvText, pvFont, (int)textBox.Width, pvSf);
            float px = isRight ? textBox.Right - sz.Width - 6 : textBox.Left - 4;
            float py = isBottom ? textBox.Bottom - sz.Height - 4 : textBox.Top - 2;
            using var pillBg = new SolidBrush(Color.FromArgb(150, 10, 14, 20));
            using var pillPath = CreateRoundedRect(new RectangleF(px, py, sz.Width + 10, sz.Height + 6), 6f);
            g.FillPath(pillBg, pillPath);
        }
        g.DrawString(pvText, pvFont, pvShadow, new RectangleF(textBox.X + 1, textBox.Y + 1, textBox.Width, textBox.Height), pvSf);
        g.DrawString(pvText, pvFont, pvBrush, textBox, pvSf);

        if (_settings.ShowOverlayFrameGraph)
        {
            SizeF tSz = g.MeasureString(pvText, pvFont, (int)textBox.Width, pvSf);
            float gw = Math.Clamp(tSz.Width, 72f, 128f);
            float gx = isRight ? textBox.Right - gw : textBox.Left;
            float gy = isBottom ? Math.Max(scr.Top + 6, textBox.Bottom - tSz.Height - 16f) : Math.Min(scr.Bottom - 16f, textBox.Top + tSz.Height + 3f);
            var pts = new PointF[16];
            for (int i = 0; i < pts.Length; i++)
            {
                float spike = (i == 9) ? 0.72f : (0.25f + (float)Math.Sin(i * 0.8) * 0.08f);
                pts[i] = new PointF(gx + (i / 15f) * gw, gy + 12f - spike * 12f);
            }
            using var gPen = new Pen(_settings.ResolveTextColor(), 1.4f);
            g.DrawLines(gPen, pts);
        }
    }

    private int DrawPerformanceSection(Graphics g, int x, int y, int w, DashboardPalette palette)
    {
        DrawSectionTitle(g, x, y, "UPDATES, LOGS & INTEGRATIONS", palette.Primary);
        int rowStep = (int)Px(48);
        y += (int)Px(32);

        DrawToggleListRow(g, x, y, w, "Remote Auto-Update Check", _isUpdating ? "Download in progress" : _updateStatusText, _settings.AutoUpdateEnabled, palette.Primary, () =>
        {
            _settings.AutoUpdateEnabled = !_settings.AutoUpdateEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        if (_isUpdating)
        {
            DrawUpdateProgressBar(g, new Rectangle(x, y, w, 38), palette, compact: false);
            y += rowStep;
        }

        bool narrow = w < 540;
        if (narrow)
        {
            DrawSettingRowHeader(g, x, y, w, "Update Source",
                string.IsNullOrWhiteSpace(_settings.UpdateManifestUrl) ? "ContentHippo/HippoLay" : _settings.UpdateManifestUrl);
            y += (int)Px(40);
            int btnW = Math.Max(88, (w - 16) / 3);
            DrawActionLink(g, new Rectangle(x, y, btnW, 28), "Patch Notes", palette.Secondary, false, () => ShowPatchNotesDialog(false));
            DrawActionLink(g, new Rectangle(x + btnW + 8, y, btnW, 28), "Set Source...", palette.Secondary, false, OpenUpdateSourceDialog);
            DrawActionLink(g, new Rectangle(x + (btnW + 8) * 2, y, w - (btnW + 8) * 2, 28), "Check Updates", palette.Primary, true, () => CheckForUpdatesRequested?.Invoke());
            y += (int)Px(38);

            DrawToggleListRow(g, x, y, w, "Thermal Alerts", "Tray warning notification + alert chime", _settings.ThermalAlertsEnabled, palette.Primary, () =>
            {
                _settings.ThermalAlertsEnabled = !_settings.ThermalAlertsEnabled;
                ApplyThemeChange();
            });
            y += (int)Px(42);
            int thIdx = _settings.ThermalAlertThresholdC <= 78 ? 0 : (_settings.ThermalAlertThresholdC <= 88 ? 1 : 2);
            DrawUnderlineTabs(g, new Rectangle(x, y, Math.Min(w, 210), 24), palette.Secondary, ["75\u00B0C", "85\u00B0C", "92\u00B0C"], thIdx, idx =>
            {
                _settings.ThermalAlertThresholdC = idx switch { 0 => 75, 1 => 85, _ => 92 };
                ApplyThemeChange();
            });
            y += (int)Px(34);
        }
        else
        {
            DrawSettingRowHeader(g, x, y, w - 380, "Update Source",
                string.IsNullOrWhiteSpace(_settings.UpdateManifestUrl) ? "ContentHippo/HippoLay" : _settings.UpdateManifestUrl);
            DrawActionLink(g, new Rectangle(x + w - 368, y + 2, 108, 28), "Patch Notes", palette.Secondary, false, () => ShowPatchNotesDialog(false));
            DrawActionLink(g, new Rectangle(x + w - 252, y + 2, 116, 28), "Set Source...", palette.Secondary, false, OpenUpdateSourceDialog);
            DrawActionLink(g, new Rectangle(x + w - 128, y + 2, 128, 28), "Check Updates", palette.Primary, true, () => CheckForUpdatesRequested?.Invoke());
            y += rowStep;

            DrawToggleListRow(g, x, y, w - 180, "Thermal Alerts", "Tray warning notification + alert chime when temp exceeds threshold", _settings.ThermalAlertsEnabled, palette.Primary, () =>
            {
                _settings.ThermalAlertsEnabled = !_settings.ThermalAlertsEnabled;
                ApplyThemeChange();
            });
            int thIdx = _settings.ThermalAlertThresholdC <= 78 ? 0 : (_settings.ThermalAlertThresholdC <= 88 ? 1 : 2);
            DrawUnderlineTabs(g, new Rectangle(x + w - 170, y + 8, 170, 24), palette.Secondary, ["75\u00B0C", "85\u00B0C", "92\u00B0C"], thIdx, idx =>
            {
                _settings.ThermalAlertThresholdC = idx switch { 0 => 75, 1 => 85, _ => 92 };
                ApplyThemeChange();
            });
            y += rowStep;
        }

        DrawToggleListRow(g, x, y, w, "Match Benchmark Logger (CSV)", "Saves FPS, 1% Low, and peak temps to Documents\\HippoLay Benchmarks", _settings.BenchmarkLoggingEnabled, palette.Secondary, () =>
        {
            _settings.BenchmarkLoggingEnabled = !_settings.BenchmarkLoggingEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawToggleListRow(g, x, y, w, "Discord Rich Presence", "Shows active game, FPS, and temps on Discord (local IPC)", _settings.DiscordRpcEnabled, Color.FromArgb(255, 88, 101, 242), () =>
        {
            _settings.DiscordRpcEnabled = !_settings.DiscordRpcEnabled;
            ApplyThemeChange();
        });
        y += rowStep;

        DrawSettingRowHeader(g, x, y, Math.Max(140, w - 150), "Benchmark CSV Folder", "View saved match performance logs");
        DrawActionLink(g, new Rectangle(x + w - 136, y + 2, 136, 28), "Open Benchmarks", palette.Primary, false, () =>
        {
            try
            {
                Directory.CreateDirectory(Services.BenchmarkLogger.BenchmarkDirectory);
                Process.Start(new ProcessStartInfo { FileName = Services.BenchmarkLogger.BenchmarkDirectory, UseShellExecute = true });
            }
            catch { }
        });
        y += rowStep;

        DrawSettingRowHeader(g, x, y, Math.Max(140, w - 140), "Quick Hotkeys", "Ctrl+Shift+F8 Shot \u00B7 F9 Color \u00B7 F10 HUD \u00B7 F11/F12");
        DrawActionLink(g, new Rectangle(x + w - 128, y + 2, 128, 28), "View Error Log", palette.Secondary, false, () =>
        {
            try
            {
                if (!File.Exists(Services.AppLogger.LogFilePath))
                {
                    Services.AppLogger.Info("Log file initialized");
                }
                Process.Start(new ProcessStartInfo { FileName = "notepad.exe", Arguments = $"\"{Services.AppLogger.LogFilePath}\"", UseShellExecute = true });
            }
            catch { }
        });
        y += rowStep;

        DrawSettingRowHeader(g, x, y, Math.Max(140, w - 160), "Uninstall HippoLay", "Remove app, startup tasks, and files");
        DrawActionLink(g, new Rectangle(x + w - 144, y + 2, 144, 28), "Uninstall...", Color.FromArgb(255, 255, 92, 108), true, UninstallHippoLay);
        return y + rowStep;
    }

    private void UninstallHippoLay()
    {
        var yesBtn = new TaskDialogButton("Uninstall");
        var cancelBtn = new TaskDialogButton("Cancel");
        var page = new TaskDialogPage
        {
            Caption = "Uninstall HippoLay",
            Heading = "Uninstall HippoLay from this PC?",
            Text = "This will close HippoLay and launch the uninstaller to remove program files and startup tasks.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { yesBtn, cancelBtn },
            DefaultButton = cancelBtn
        };
        if (TaskDialog.ShowDialog(this, page) != yesBtn)
        {
            return;
        }

        try
        {
            string baseDir = AppContext.BaseDirectory;
            string? uninsExe = Directory.Exists(baseDir)
                ? Directory.GetFiles(baseDir, "unins*.exe", SearchOption.TopDirectoryOnly).FirstOrDefault()
                : null;

            if (!string.IsNullOrEmpty(uninsExe))
            {
                Process.Start(new ProcessStartInfo { FileName = uninsExe, UseShellExecute = true });
                ExitRequested?.Invoke();
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = "ms-settings:appsfeatures", UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Services.AppLogger.Error("DashboardForm.UninstallHippoLay", ex);
            MessageBox.Show(this, $"Could not launch uninstaller: {ex.Message}", "HippoLay Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public void ResetFpsStatsForNewGame()
    {
        _minFps = int.MaxValue;
        _maxFps = 0;
        _fpsSum = 0;
        _fpsSamples = 0;
        _onePctLowFps = 0;
        _pointOnePctLowFps = 0;
    }

    private void ResetSessionStats()
    {
        _minFps = int.MaxValue;
        _maxFps = 0;
        _fpsSum = 0;
        _fpsSamples = 0;
        _onePctLowFps = 0;
        _pointOnePctLowFps = 0;
        _fpsHistory.Clear();
        _gpuHistory.Clear();
        _cpuHistory.Clear();
        _sessionClock.Restart();
        Invalidate();
    }

    private void CopyTelemetrySnapshot()
    {
        try
        {
            string game = string.IsNullOrWhiteSpace(_metrics.ActiveProcessName)
                ? "Desktop"
                : Path.GetFileNameWithoutExtension(_metrics.ActiveProcessName);
            string fps = _metrics.Fps?.ToString(CultureInfo.InvariantCulture) ?? "0";
            string avg = _fpsSamples > 0 ? (_fpsSum / _fpsSamples).ToString(CultureInfo.InvariantCulture) : "0";
            string low = _onePctLowFps > 0 ? _onePctLowFps.ToString(CultureInfo.InvariantCulture) : "--";
            string gpu = $"{(_metrics.GpuTempC.HasValue ? $"{Math.Round(_metrics.GpuTempC.Value):0}°C " : "")}{(_metrics.GpuUsagePct.HasValue ? $"{Math.Round(_metrics.GpuUsagePct.Value):0}%" : "--%")}";
            string cpu = $"{(_metrics.CpuTempC.HasValue ? $"{Math.Round(_metrics.CpuTempC.Value):0}°C " : "")}{(_metrics.CpuUsagePct.HasValue ? $"{Math.Round(_metrics.CpuUsagePct.Value):0}%" : "--%")}";
            string ram = _metrics.RamUsedGb.HasValue && _metrics.RamTotalGb.HasValue
                ? $"{_metrics.RamUsedGb.Value.ToString("0.0", CultureInfo.InvariantCulture)}/{_metrics.RamTotalGb.Value.ToString("0", CultureInfo.InvariantCulture)} GB"
                : "--";
            string ver = $"v{Services.UpdateService.CurrentVersion.Major}.{Services.UpdateService.CurrentVersion.Minor}.{Services.UpdateService.CurrentVersion.Build}";

            Clipboard.SetText($"HippoLay {ver} | Target: {game} | FPS: {fps} (AVG {avg}, 1% {low}) | GPU: {gpu} | CPU: {cpu} | RAM: {ram}");
            _copiedFlashUntilMs = Environment.TickCount64 + 1600;
            Invalidate();
        }
        catch
        {
            // Ignore clipboard lock errors
        }
    }

    // =========================================================================
    // SHARED UI PRIMITIVES & VECTOR ICONS
    // =========================================================================
    private void DrawActionLink(Graphics g, Rectangle rect, string label, Color accent, bool active, Action onClick, bool isDanger = false)
    {
        if (_settingsOpen) _settingTips.Add((rect, label + (string.IsNullOrEmpty(_currentSettingDescription) ? string.Empty : "\n" + _currentSettingDescription)));
        _clickTargets.Add(new ClickTarget(rect, onClick));
        bool hovered = rect.Contains(_mousePos);

        if (hovered || active)
        {
            using var pill = CreateRoundedRect(rect, 6f);
            Color fill = isDanger ? Color.FromArgb(45, 235, 68, 78) : GlassSurface(active ? 32 : 18, active ? 26 : 14);
            using var bg = new SolidBrush(fill);
            g.FillPath(bg, pill);
        }

        if (active)
        {
            using var dot = new SolidBrush(accent);
            g.FillEllipse(dot, rect.Left + rect.Width / 2f - 2f, rect.Bottom - 3f, 4f, 4f);
        }

        using var font = new Font("Segoe UI", Px(12f), active ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        Color textCol = isDanger
            ? (hovered ? Color.FromArgb(255, 130, 138) : Color.FromArgb(225, 100, 108))
            : (active || hovered ? TextMainColor : TextMutedColor);
        using var txt = new SolidBrush(textCol);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        ResponsiveText.Draw(g, label, font, txt, rect, sf);
    }

    private void DrawWindowGlyph(Graphics g, Rectangle rect, string glyph, Color color, bool isClose, Action onClick)
    {
        _clickTargets.Add(new ClickTarget(rect, onClick));
        bool hovered = rect.Contains(_mousePos);

        if (hovered)
        {
            using var pill = CreateRoundedRect(rect, 6f);
            using var hoverBg = new SolidBrush(isClose ? Color.FromArgb(205, 210, 48, 58) : GlassSurface(28, 22));
            g.FillPath(hoverBg, pill);
        }

        using var pen = new Pen(hovered ? (isClose ? Color.White : TextMainColor) : color, 1.5f);
        float cx = rect.Left + rect.Width / 2f;
        float cy = rect.Top + rect.Height / 2f;
        if (glyph == "min")
        {
            g.DrawLine(pen, cx - 5f, cy + 2f, cx + 5f, cy + 2f);
        }
        else if (glyph is "max" or "restore")
        {
            g.DrawRectangle(pen, cx - 4.5f, cy - 4.5f, 9f, 9f);
        }
        else
        {
            g.DrawLine(pen, cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f);
            g.DrawLine(pen, cx + 4.5f, cy - 4.5f, cx - 4.5f, cy + 4.5f);
        }
    }

    private void DrawVectorIconButton(Graphics g, Rectangle rect, Color accent, bool active, Action<Graphics, Rectangle, Color> drawIcon, Action onClick)
    {
        _clickTargets.Add(new ClickTarget(rect, onClick));
        bool hovered = rect.Contains(_mousePos);

        if (hovered || active)
        {
            using var pill = CreateRoundedRect(rect, 6f);
            using var bg = new SolidBrush(Color.FromArgb(active ? 36 : 22, hovered ? Color.White : accent));
            g.FillPath(bg, pill);
        }

        Color iconColor = hovered ? Color.White : (active ? accent : Color.FromArgb(180, 192, 208));
        drawIcon(g, rect, iconColor);
    }

    private static void DrawGridIcon(Graphics g, Rectangle r, Color c)
    {
        int cx = r.Left + r.Width / 2;
        int cy = r.Top + r.Height / 2;
        using var b = new SolidBrush(c);
        using var topLeft = CreateRoundedRect(new RectangleF(cx - 8, cy - 8, 7, 7), 2f);
        using var topRight = CreateRoundedRect(new RectangleF(cx + 1, cy - 8, 7, 7), 2f);
        using var bottomLeft = CreateRoundedRect(new RectangleF(cx - 8, cy + 1, 7, 7), 2f);
        using var bottomRight = CreateRoundedRect(new RectangleF(cx + 1, cy + 1, 7, 7), 2f);
        g.FillPath(b, topLeft);
        g.FillPath(b, topRight);
        g.FillPath(b, bottomLeft);
        g.FillPath(b, bottomRight);
    }

    private static void DrawMinimalIcon(Graphics g, Rectangle r, Color c)
    {
        int cx = r.Left + r.Width / 2;
        int cy = r.Top + r.Height / 2;
        using var p = new Pen(c, 1.8f);
        g.DrawEllipse(p, cx - 6, cy - 6, 12, 12);
        using var b = new SolidBrush(c);
        g.FillEllipse(b, cx - 2, cy - 2, 4, 4);
    }

    private static void DrawHudLayersIcon(Graphics g, Rectangle r, Color c)
    {
        int cx = r.Left + r.Width / 2;
        int cy = r.Top + r.Height / 2;
        using var p = new Pen(c, 1.6f);
        using var outline = CreateRoundedRect(new RectangleF(cx - 8, cy - 6, 16, 12), 3f);
        g.DrawPath(p, outline);
        g.DrawLine(p, cx - 3, cy, cx + 3, cy);
        g.DrawLine(p, cx, cy - 3, cx, cy + 3);
    }

    private static void DrawSlidersIcon(Graphics g, Rectangle r, Color c)
    {
        int cx = r.Left + r.Width / 2;
        int cy = r.Top + r.Height / 2;
        using var p = new Pen(c, 1.6f);
        using var b = new SolidBrush(c);
        g.DrawLine(p, cx - 7, cy - 4, cx + 7, cy - 4);
        g.DrawLine(p, cx - 7, cy, cx + 7, cy);
        g.DrawLine(p, cx - 7, cy + 4, cx + 7, cy + 4);
        g.FillEllipse(b, cx - 4, cy - 6, 4, 4);
        g.FillEllipse(b, cx + 1, cy - 2, 4, 4);
        g.FillEllipse(b, cx - 2, cy + 2, 4, 4);
    }

    private static void DrawPowerIcon(Graphics g, Rectangle r, Color c)
    {
        int cx = r.Left + r.Width / 2;
        int cy = r.Top + r.Height / 2;
        using var p = new Pen(c, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(p, cx - 6, cy - 5, 12, 12, -55, 290);
        g.DrawLine(p, cx, cy - 7, cx, cy - 1);
    }

    private static void DrawPrevIcon(Graphics g, Rectangle r, Color c)
    {
        int cx = r.Left + r.Width / 2;
        int cy = r.Top + r.Height / 2;
        using var b = new SolidBrush(c);
        g.FillRectangle(b, cx - 6, cy - 5, 2, 10);
        g.FillPolygon(b, new Point[] { new(cx - 3, cy), new(cx + 5, cy - 5), new(cx + 5, cy + 5) });
    }

    private static void DrawNextIcon(Graphics g, Rectangle r, Color c)
    {
        int cx = r.Left + r.Width / 2;
        int cy = r.Top + r.Height / 2;
        using var b = new SolidBrush(c);
        g.FillPolygon(b, new Point[] { new(cx + 3, cy), new(cx - 5, cy - 5), new(cx - 5, cy + 5) });
        g.FillRectangle(b, cx + 4, cy - 5, 2, 10);
    }

    private static void DrawPlayPauseIcon(Graphics g, Rectangle r, Color c)
    {
        int cx = r.Left + r.Width / 2;
        int cy = r.Top + r.Height / 2;
        using var b = new SolidBrush(c);
        g.FillPolygon(b, new Point[] { new(cx - 6, cy - 5), new(cx - 6, cy + 5), new(cx, cy) });
        g.FillRectangle(b, cx + 2, cy - 5, 2, 10);
        g.FillRectangle(b, cx + 5, cy - 5, 2, 10);
    }

    private static void DrawSpeakerIcon(Graphics g, Rectangle r, Color c, bool muted)
    {
        int cx = r.Left + r.Width / 2;
        int cy = r.Top + r.Height / 2;
        using var b = new SolidBrush(c);
        using var p = new Pen(c, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };

        g.FillPolygon(b, new Point[]
        {
            new(cx - 6, cy - 2), new(cx - 3, cy - 2), new(cx + 1, cy - 5),
            new(cx + 1, cy + 5), new(cx - 3, cy + 2), new(cx - 6, cy + 2)
        });

        if (muted)
        {
            g.DrawLine(p, cx + 3, cy - 3, cx + 7, cy + 3);
            g.DrawLine(p, cx + 7, cy - 3, cx + 3, cy + 3);
        }
        else
        {
            g.DrawArc(p, cx - 1, cy - 4, 6, 8, -50, 100);
            g.DrawArc(p, cx - 1, cy - 6, 9, 12, -50, 100);
        }
    }

    private static void DrawHippoLogo(Graphics g, RectangleF r, DashboardPalette palette)
    {
        float x = r.X, y = r.Y, s = r.Width;
        var hex = new PointF[]
        {
            new(x + s * 0.50f, y + s * 0.04f), new(x + s * 0.93f, y + s * 0.27f),
            new(x + s * 0.93f, y + s * 0.73f), new(x + s * 0.50f, y + s * 0.96f),
            new(x + s * 0.07f, y + s * 0.73f), new(x + s * 0.07f, y + s * 0.27f)
        };

        using (var bg = new SolidBrush(Color.FromArgb(240, 18, 22, 30)))
        using (var pen = new Pen(palette.Primary, 1.5f))
        {
            g.FillPolygon(bg, hex);
            g.DrawPolygon(pen, hex);
        }

        using var earBrush = new SolidBrush(palette.Primary);
        g.FillEllipse(earBrush, x + s * 0.22f, y + s * 0.23f, s * 0.16f, s * 0.16f);
        g.FillEllipse(earBrush, x + s * 0.62f, y + s * 0.23f, s * 0.16f, s * 0.16f);

        using var snoutPath = CreateRoundedRect(new RectangleF(x + s * 0.22f, y + s * 0.34f, s * 0.56f, s * 0.40f), s * 0.12f);
        using var snoutBrush = new SolidBrush(Color.FromArgb(236, 242, 250));
        g.FillPath(snoutBrush, snoutPath);

        using var visorBrush = new SolidBrush(palette.Secondary);
        g.FillRectangle(visorBrush, x + s * 0.28f, y + s * 0.41f, s * 0.44f, Math.Max(2f, s * 0.08f));

        using var dotBrush = new SolidBrush(Color.FromArgb(16, 20, 28));
        g.FillEllipse(dotBrush, x + s * 0.32f, y + s * 0.56f, s * 0.09f, s * 0.09f);
        g.FillEllipse(dotBrush, x + s * 0.59f, y + s * 0.56f, s * 0.09f, s * 0.09f);
    }

    private static void DrawSparkline(Graphics g, Rectangle plot, Queue<float> values, Color color, float maxValue, bool fillArea)
    {
        if (values.Count < 2) return;

        float[] arr = values.ToArray();
        var pts = new PointF[arr.Length];
        float stepX = plot.Width / (float)(HistoryCapacity - 1);
        int startOffset = HistoryCapacity - arr.Length;

        for (int i = 0; i < arr.Length; i++)
        {
            float norm = Math.Clamp(arr[i] / Math.Max(1f, maxValue), 0f, 1f);
            float x = plot.Left + (startOffset + i) * stepX;
            float y = plot.Bottom - norm * (plot.Height - 4) - 2;
            pts[i] = new PointF(x, y);
        }

        if (fillArea)
        {
            using var areaPath = new GraphicsPath();
            areaPath.AddCurve(pts, 0.35f);
            areaPath.AddLine(pts[^1].X, plot.Bottom - 1, pts[0].X, plot.Bottom - 1);
            areaPath.CloseFigure();
            using var areaBrush = new LinearGradientBrush(plot, Color.FromArgb(55, color), Color.FromArgb(4, color), LinearGradientMode.Vertical);
            g.FillPath(areaBrush, areaPath);
        }

        using var pen = new Pen(color, 2f) { LineJoin = LineJoin.Round };
        g.DrawCurve(pen, pts, 0.35f);

        PointF lastPt = pts[^1];
        using var glow = new SolidBrush(Color.FromArgb(65, color));
        using var dot = new SolidBrush(color);
        g.FillEllipse(glow, lastPt.X - 5f, lastPt.Y - 5f, 10f, 10f);
        g.FillEllipse(dot, lastPt.X - 2.5f, lastPt.Y - 2.5f, 5f, 5f);
    }

    private void DrawSectionTitle(Graphics g, int x, int y, string title, Color accent)
    {
        using var font = new Font("Segoe UI", Px(13.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(accent);
        g.DrawString(title, font, brush, x, y);
    }

    private void DrawSettingRowHeader(Graphics g, int x, int y, int w, string title, string subtitle)
    {
        using var tFont = new Font("Segoe UI", Px(14f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var sFont = new Font("Segoe UI", Px(12f), FontStyle.Regular, GraphicsUnit.Pixel);
        using var sBrush = new SolidBrush(TextMutedColor);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        int safeW = Math.Max(1, w);
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            _currentSettingDescription = title + "\n" + subtitle;
            _settingTips.Add((new Rectangle(x, y, safeW, Math.Max(1, (int)Px(38))), _currentSettingDescription));
        }
        float titleWidth = safeW;
        if (!string.IsNullOrWhiteSpace(subtitle) && safeW > Px(40))
        {
            float iconSize = Px(14);
            titleWidth = safeW - iconSize - Px(6);
            float measured = g.MeasureString(title, tFont, int.MaxValue, StringFormat.GenericTypographic).Width;
            float iconX = x + Math.Min(measured + Px(5), titleWidth + Px(3));
            var iconRect = new RectangleF(iconX, y + Px(2), iconSize, iconSize);
            using var iconPen = new Pen(TextMutedColor, Math.Max(1f, Px(1)));
            using var iconBrush = new SolidBrush(TextMutedColor);
            using var iconFont = new Font("Segoe UI", Px(9), FontStyle.Bold, GraphicsUnit.Pixel);
            using var iconFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawEllipse(iconPen, iconRect);
            g.DrawString("i", iconFont, iconBrush, iconRect, iconFormat);
            _settingTips.Add((Rectangle.Ceiling(iconRect), _currentSettingDescription));
        }
        ResponsiveText.Draw(g, title, tFont, TextMainBrush, new RectangleF(x, y, titleWidth, Px(19)), sf);
        ResponsiveText.Draw(g, subtitle, sFont, sBrush, new RectangleF(x, y + Px(19), safeW, Px(17)), sf);
    }

    private void DrawToggleListRow(Graphics g, int x, int y, int w, string title, string subtitle, bool isOn, Color accent, Action onToggle)
    {
        int rowH = (int)Px(42);
        var rowRect = new Rectangle(x, y, w, rowH);
        _clickTargets.Add(new ClickTarget(rowRect, onToggle));
        _settingTips.Add((rowRect, title + "\n" + subtitle));
        if (rowRect.Contains(_mousePos))
        {
            using var hover = new SolidBrush(GlassSurface(12, 8));
            using var hoverPath = CreateRoundedRect(rowRect, Px(12));
            g.FillPath(hover, hoverPath);
        }
        int swW = (int)Px(36), swH = (int)Px(18), swX = x + w - swW, swY = y + (rowH - swH) / 2;
        DrawSettingRowHeader(g, x, y + 2, w - swW - (int)Px(18), title, subtitle);

        using var trackPath = CreateRoundedRect(new RectangleF(swX, swY, swW, swH), swH / 2f);
        using var trackBrush = new SolidBrush(isOn ? accent : (_settings.IsDayMode ? Color.FromArgb(203, 213, 225) : Color.FromArgb(44, 52, 66)));
        g.FillPath(trackBrush, trackPath);

        float inset = Px(3), thumbSize = swH - inset * 2;
        float thumbX = isOn ? swX + swW - inset - thumbSize : swX + inset;
        g.FillEllipse(Brushes.White, thumbX, swY + inset, thumbSize, thumbSize);

        using var linePen = new Pen(GlassSurface(24, 22), 1f);
        g.DrawLine(linePen, x, y + rowH + 2, x + w, y + rowH + 2);
    }

    private void DrawMiniSwitchGroup(Graphics g, int rightX, int y, (string Label, bool IsOn, Color Accent, Action OnToggle)[] items)
    {
        using var font = new Font("Segoe UI", Px(11.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        int h = (int)Px(24);
        int gap = (int)Px(5);
        int curRight = rightX;

        for (int i = items.Length - 1; i >= 0; i--)
        {
            SizeF textSz = g.MeasureString(items[i].Label, font, 200, StringFormat.GenericTypographic);
            int pillW = (int)MathF.Ceiling(textSz.Width + Px(28));
            var r = new Rectangle(curRight - pillW, y, pillW, h);
            DrawMiniSwitch(g, r, items[i].Label, items[i].IsOn, items[i].Accent, items[i].OnToggle);
            curRight = r.Left - gap;
        }
    }

    private void DrawMiniSwitch(Graphics g, Rectangle rect, string label, bool isOn, Color accent, Action onToggle)
    {
        if (_settingsOpen) _settingTips.Add((rect, label + (string.IsNullOrEmpty(_currentSettingDescription) ? string.Empty : "\n" + _currentSettingDescription)));
        _clickTargets.Add(new ClickTarget(rect, onToggle));
        bool hovered = rect.Contains(_mousePos);

        using var path = CreateRoundedRect(rect, 11f);
        using var bg = new SolidBrush(isOn ? Color.FromArgb(45, accent) : GlassSurface(hovered ? 28 : 16, hovered ? 24 : 12));
        g.FillPath(bg, path);

        using var dot = new SolidBrush(isOn ? accent : Color.FromArgb(95, 108, 125));
        g.FillEllipse(dot, rect.Left + 8, rect.Top + 7, 8, 8);

        using var font = new Font("Segoe UI", Px(11.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var txt = new SolidBrush(isOn ? TextMainColor : TextMutedColor);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(label, font, txt, new Rectangle(rect.Left + 20, rect.Top, rect.Width - 22, rect.Height), sf);
    }

    private void DrawUnderlineTabs(Graphics g, Rectangle rect, Color accent, string[] labels, int selectedIndex, Action<int> onSelect)
    {
        float tabW = rect.Width / (float)labels.Length;
        using var font = new Font("Segoe UI", Math.Max(11f, Px(11f)), FontStyle.Bold, GraphicsUnit.Pixel);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        for (int i = 0; i < labels.Length; i++)
        {
            var r = new Rectangle((int)Math.Round(rect.Left + i * tabW), rect.Top, (int)Math.Round(tabW), rect.Height);
            int idx = i;
            _clickTargets.Add(new ClickTarget(r, () => onSelect(idx)));
            if (_settingsOpen) _settingTips.Add((r, labels[i] + (string.IsNullOrEmpty(_currentSettingDescription) ? string.Empty : "\n" + _currentSettingDescription)));

            bool sel = i == selectedIndex;
            bool hov = r.Contains(_mousePos);
            if (sel || hov)
            {
                using var path = CreateRoundedRect(r, Px(12));
                using var bg = new SolidBrush(GlassSurface(sel ? 38 : 14, sel ? 26 : 12));
                g.FillPath(bg, path);
            }

            using var txt = new SolidBrush(sel ? TextMainColor : TextMutedColor);
            ResponsiveText.Draw(g, labels[i], font, txt, r, sf);
        }
    }

    private void DrawColorOrbRow(Graphics g, Rectangle rect, string label, Color swatch, Action<Color> onPicked)
    {
        if (_settingsOpen) _settingTips.Add((rect, label + "\nChoose a color."));
        _clickTargets.Add(new ClickTarget(rect, () =>
        {
            using var dlg = new ColorDialog { Color = swatch, FullOpen = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) onPicked(dlg.Color);
        }));

        bool hovered = rect.Contains(_mousePos);
        if (hovered)
        {
            using var pill = CreateRoundedRect(rect, 14f);
            using var bg = new SolidBrush(Color.FromArgb(24, 255, 255, 255));
            g.FillPath(bg, pill);
        }

        using var orb = new SolidBrush(swatch);
        using var ring = new Pen(Color.FromArgb(120, 255, 255, 255), 1f);
        g.FillEllipse(orb, rect.Left + 6, rect.Top + 6, 16, 16);
        g.DrawEllipse(ring, rect.Left + 6, rect.Top + 6, 16, 16);

        using var font = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var txt = new SolidBrush(hovered ? TextMainColor : TextMutedColor);
        using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(label, font, txt, new Rectangle(rect.Left + 28, rect.Top, rect.Width - 30, rect.Height), sf);
    }

    private void DrawDropdownBox(Graphics g, Rectangle rect, string label, Color swatch, bool isOpen, Action onClick)
    {
        _clickTargets.Add(new ClickTarget(rect, onClick));
        bool hovered = rect.Contains(_mousePos);

        using var path = CreateRoundedRect(rect, 8f);
        Color boxBg = _settings.IsDayMode
            ? (hovered || isOpen ? Color.FromArgb(255, 238, 242, 248) : Color.FromArgb(255, 246, 249, 253))
            : (hovered || isOpen ? Color.FromArgb(255, 26, 32, 44) : Color.FromArgb(255, 18, 22, 30));
        using var bg = new SolidBrush(boxBg);
        using var border = new Pen(isOpen ? swatch : (hovered ? Color.FromArgb(140, swatch) : CardBorderColor), 1f);
        g.FillPath(bg, path);
        g.DrawPath(border, path);

        using var dot = new SolidBrush(swatch);
        g.FillEllipse(dot, rect.Left + 12, rect.Top + 10, 12, 12);

        using var font = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var txt = new SolidBrush(TextMainColor);
        using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(label, font, txt, new Rectangle(rect.Left + 32, rect.Top, rect.Width - 60, rect.Height), sf);

        using var chevSf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(isOpen ? "\u25B4" : "\u25BE", font, txt, new Rectangle(rect.Right - 28, rect.Top, 24, rect.Height), chevSf);
    }

    private void DrawDropdownList(Graphics g, Rectangle anchorRect, (DashboardThemePreset Preset, string Name, Color Swatch)[] items, DashboardThemePreset selected, Action<DashboardThemePreset> onSelect)
    {
        int itemH = 28;
        var listRect = new Rectangle(anchorRect.Left, anchorRect.Bottom + 4, anchorRect.Width, items.Length * itemH + 8);
        _clickTargets.Add(new ClickTarget(listRect, () => { }));

        using var path = CreateRoundedRect(listRect, 8f);
        using var bg = new SolidBrush(_settings.IsDayMode ? Color.FromArgb(252, 248, 250, 253) : Color.FromArgb(252, 16, 20, 28));
        using var border = new Pen(_settings.IsDayMode ? CardBorderColor : Color.FromArgb(65, 255, 255, 255), 1f);
        g.FillPath(bg, path);
        g.DrawPath(border, path);

        using var font = new Font("Segoe UI", 11.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var r = new Rectangle(listRect.Left + 4, listRect.Top + 4 + i * itemH, listRect.Width - 8, itemH);
            _clickTargets.Add(new ClickTarget(r, () => onSelect(item.Preset)));

            bool isSel = item.Preset == selected;
            bool isHov = r.Contains(_mousePos);
            if (isSel || isHov)
            {
                using var itemPath = CreateRoundedRect(r, 6f);
                using var itemBg = new SolidBrush(isSel ? Color.FromArgb(50, item.Swatch) : GlassSurface(22, 16));
                g.FillPath(itemBg, itemPath);
            }

            using var orb = new SolidBrush(item.Swatch);
            g.FillEllipse(orb, r.Left + 10, r.Top + 9, 10, 10);

            using var txt = new SolidBrush(isSel || isHov ? TextMainColor : TextMutedColor);
            g.DrawString(item.Name, font, txt, new Rectangle(r.Left + 28, r.Top, r.Width - 34, r.Height), sf);
        }
    }

    private void ResetFpsStats()
    {
        _minFps = int.MaxValue;
        _maxFps = 0;
        _fpsSum = 0;
        _fpsSamples = 0;
        _onePctLowFps = 0;
        _pointOnePctLowFps = 0;
        Invalidate();
    }

    private void PollSpotifyTitleIfNeeded()
    {
        long now = Environment.TickCount64;
        if (now - _lastSpotifyPollMs < 1500) return;
        _lastSpotifyPollMs = now;

        try
        {
            if (SpotifyAudioMixer.TryGetMasterVolume(out float sysVol, out bool sysMuted))
            {
                _sysVolume = sysVol;
                _sysMuted = sysMuted;
            }

            (string srcLabel, string trackTitle, bool isPlaying) = SpotifyAudioMixer.QueryActiveMediaTrack();
            _mediaSourceLabel = srcLabel;
            _spotifyTrack = trackTitle;
            _spotifyRunning = isPlaying || !srcLabel.Equals("MEDIA DECK", StringComparison.OrdinalIgnoreCase);

            if (!_draggingSpotifyVolume)
            {
                if (SpotifyAudioMixer.TryGetChannelVolume(_activeMixerChannel, _metrics.ActiveProcessName, out float vol, out bool muted))
                {
                    _spotifyVolume = vol;
                    _spotifyMuted = muted;
                    _channelHasSession = true;
                }
                else
                {
                    _channelHasSession = false;
                }
            }
        }
        catch { }
    }

    private void SendMediaKey(byte vk)
    {
        NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
        NativeMethods.keybd_event(vk, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        _lastSpotifyPollMs = -5000;
    }

    private void UpdateSpotifyVolumeFromMouse(int mouseX)
    {
        if (_spotifyVolTrackRect.Width <= 8) return;
        float norm = Math.Clamp((mouseX - (_spotifyVolTrackRect.Left + 4f)) / (_spotifyVolTrackRect.Width - 8f), 0f, 1f);
        _spotifyVolume = norm;
        _spotifyMuted = false;
        if (SpotifyAudioMixer.SetChannelVolume(_activeMixerChannel, _metrics.ActiveProcessName, norm))
        {
            _channelHasSession = true;
        }
        Invalidate();
    }

    private void OpenSpotifySongPicker()
    {
        using var dlg = new Form
        {
            Text = "HippoLay \u2014 Spotify Song Picker",
            Size = new Size(440, 360),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Color.FromArgb(16, 20, 28),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5f)
        };

        var lblSearch = new Label { Text = "Search Song, Artist, or paste Spotify URI / Link:", Location = new Point(16, 14), AutoSize = true, ForeColor = Color.FromArgb(170, 184, 202) };
        var txtQuery = new TextBox { Location = new Point(16, 38), Width = 300, BackColor = Color.FromArgb(24, 30, 42), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        var btnPlay = new Button { Text = "Play / Search", Location = new Point(324, 36), Width = 88, Height = 26, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0x1D, 0xB9, 0x54), ForeColor = Color.Black };
        btnPlay.FlatAppearance.BorderSize = 0;

        var lblPicks = new Label { Text = "Saved Quick Picks (double-click to open in Spotify):", Location = new Point(16, 78), AutoSize = true, ForeColor = Color.FromArgb(170, 184, 202) };
        var listBox = new ListBox { Location = new Point(16, 102), Width = 396, Height = 164, BackColor = Color.FromArgb(22, 27, 38), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        foreach (string item in _settings.SpotifyQuickPicks) listBox.Items.Add(item);

        var btnSave = new Button { Text = "+ Save to Picks", Location = new Point(16, 278), Width = 115, Height = 28, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(32, 40, 54), ForeColor = Color.White };
        var btnRemove = new Button { Text = "Remove Pick", Location = new Point(138, 278), Width = 105, Height = 28, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(46, 24, 28), ForeColor = Color.FromArgb(255, 140, 148) };

        void LaunchSpotifyTarget(string query)
        {
            string trimmed = query.Trim();
            if (string.IsNullOrEmpty(trimmed)) return;
            string uri = trimmed.StartsWith("spotify:", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("https://open.spotify.com/", StringComparison.OrdinalIgnoreCase)
                ? trimmed : $"spotify:search:{Uri.EscapeDataString(trimmed)}";
            try { Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true }); } catch { }
        }

        btnPlay.Click += (_, _) => LaunchSpotifyTarget(txtQuery.Text);
        txtQuery.KeyDown += (_, ke) => { if (ke.KeyCode == Keys.Enter) { LaunchSpotifyTarget(txtQuery.Text); ke.SuppressKeyPress = true; } };
        listBox.DoubleClick += (_, _) => { if (listBox.SelectedItem is string s) LaunchSpotifyTarget(s); };
        btnSave.Click += (_, _) =>
        {
            string q = txtQuery.Text.Trim();
            if (!string.IsNullOrEmpty(q) && !_settings.SpotifyQuickPicks.Contains(q, StringComparer.OrdinalIgnoreCase))
            {
                _settings.SpotifyQuickPicks.Add(q);
                listBox.Items.Add(q);
                ApplyThemeChange();
            }
        };
        btnRemove.Click += (_, _) =>
        {
            if (listBox.SelectedItem is string s) { _settings.SpotifyQuickPicks.Remove(s); listBox.Items.Remove(s); ApplyThemeChange(); }
        };

        dlg.Controls.AddRange(new Control[] { lblSearch, txtQuery, btnPlay, lblPicks, listBox, btnSave, btnRemove });
        dlg.ShowDialog(this);
    }

    private void OpenUpdateSourceDialog()
    {
        using var dlg = new Form
        {
            Text = "HippoLay \u2014 Remote Update Source",
            Size = new Size(460, 170),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Color.FromArgb(16, 20, 28),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5f)
        };

        var lbl = new Label { Text = "Enter update source (e.g. ContentHippo/HippoLay):", Location = new Point(16, 14), AutoSize = true, ForeColor = Color.FromArgb(170, 184, 202) };
        var txt = new TextBox { Text = _settings.UpdateManifestUrl, Location = new Point(16, 40), Width = 412, BackColor = Color.FromArgb(24, 30, 42), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        var btnSave = new Button { Text = "Save", Location = new Point(340, 82), Width = 88, Height = 28, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0x8B, 0xC5, 0x3F), ForeColor = Color.Black };
        btnSave.FlatAppearance.BorderSize = 0;
        btnSave.Click += (_, _) => { _settings.UpdateManifestUrl = txt.Text.Trim(); ApplyThemeChange(); dlg.Close(); };

        dlg.Controls.AddRange(new Control[] { lbl, txt, btnSave });
        dlg.ShowDialog(this);
    }

    private void ShowPatchNotesDialog(bool isPostUpdate)
    {
        DashboardPalette palette = _settings.ResolveDashboardPalette();
        string curVer = $"v{Services.UpdateService.CurrentVersion.Major}.{Services.UpdateService.CurrentVersion.Minor}.{Services.UpdateService.CurrentVersion.Build}";

        using var dlg = new Form
        {
            Text = isPostUpdate ? $"HippoLay Updated to {curVer} \u2014 Patch Notes" : $"HippoLay {curVer} \u2014 Patch Notes",
            Size = new Size(520, 420),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Color.FromArgb(14, 18, 26),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9.5f)
        };

        var header = new Label
        {
            Text = isPostUpdate ? $"What's New in HippoLay {curVer}" : "HippoLay Release History & Patch Notes",
            Location = new Point(18, 14),
            AutoSize = true,
            Font = new Font("Segoe UI", 12f),
            ForeColor = palette.Primary
        };

        var sb = new System.Text.StringBuilder();
        foreach (Services.PatchNoteEntry entry in isPostUpdate ? Services.PatchNotesCatalog.Entries.Take(1) : Services.PatchNotesCatalog.Entries)
        {
            sb.AppendLine($"{entry.Version}  ({entry.Date})");
            foreach (string note in entry.Notes)
            {
                sb.AppendLine($"  \u2022 {note}");
            }
            sb.AppendLine();
        }

        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Location = new Point(18, 48),
            Size = new Size(468, 282),
            BackColor = Color.FromArgb(20, 26, 36),
            ForeColor = Color.FromArgb(225, 232, 242),
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 9.5f),
            Text = sb.ToString().TrimEnd()
        };
        box.SelectionStart = 0;
        box.SelectionLength = 0;

        var btnOk = new Button
        {
            Text = "Got it",
            Location = new Point(398, 342),
            Width = 88,
            Height = 30,
            FlatStyle = FlatStyle.Flat,
            BackColor = palette.Primary,
            ForeColor = Color.Black,
            Font = new Font("Segoe UI", 9.5f)
        };
        btnOk.FlatAppearance.BorderSize = 0;
        btnOk.Click += (_, _) => dlg.Close();

        dlg.Controls.AddRange(new Control[] { header, box, btnOk });
        if (isPostUpdate)
        {
            var history = new Button
            {
                Text = "Previous releases",
                Location = new Point(18, 342),
                Width = 150,
                Height = 30,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(33, 41, 54),
                ForeColor = Color.White
            };
            history.FlatAppearance.BorderSize = 0;
            history.Click += (_, _) => { dlg.Close(); BeginInvoke(() => ShowPatchNotesDialog(false)); };
            dlg.Controls.Add(history);
        }
        dlg.ShowDialog(this);
    }

    private string FormatTempDashboard(float? tempC)
    {
        if (!tempC.HasValue) return "N/A";
        float val = _settings.UseFahrenheit ? tempC.Value * 9f / 5f + 32f : tempC.Value;
        return $"{Math.Round(val):0}{(_settings.UseFahrenheit ? "\u00B0F" : "\u00B0C")}";
    }

    internal string BuildIngamePreviewText()
    {
        var parts = new List<string>(9);
        bool single = _settings.LayoutMode == OverlayLayoutMode.SingleLine;
        if (_settings.ShowFps)
        {
            string lowSuffix = _settings.ShowOnePctLowInOverlay ? " (1% 128)" : "";
            string low01Suffix = _settings.ShowPointOnePctLowInOverlay ? " (0.1% 114)" : "";
            string ft = _settings.ShowFrameTimeInOverlay ? " (6.9ms)" : string.Empty;
            parts.Add(single ? $"FPS 144{lowSuffix}{low01Suffix}{ft}" : $"FPS  144{lowSuffix}{low01Suffix}{ft}");
        }
        string gT = _settings.UseFahrenheit ? "147\u00B0F" : "64\u00B0C";
        string cT = _settings.UseFahrenheit ? "136\u00B0F" : "58\u00B0C";
        if (_settings.ShowGpu) parts.Add(single ? $"GPU {gT} 92%" : $"GPU   {gT}   92%");
        if (_settings.ShowCpu) parts.Add(single ? $"CPU {cT} 41%" : $"CPU   {cT}   41%");
        if (_settings.ShowVramInOverlay) parts.Add("VRAM 8.4/16GB");
        if (_settings.ShowPowerInOverlay) parts.Add(single ? "PWR 215W/88W" : "PWR  G:215W C:88W");
        if (_settings.ShowRam)
        {
            string ram = _settings.RamFormat switch { RamDisplayFormat.Gigabytes => "14.2GB", RamDisplayFormat.Percentage => "44%", _ => "14.2GB (44%)" };
            parts.Add(single ? $"RAM {ram}" : $"RAM  {ram}");
        }
        if (_settings.ShowNetworkInOverlay) parts.Add(single ? "NET \u219342.1 \u21918.4" : "NET  \u219342.1 \u21918.4 Mbps");
        if (_settings.ShowClockInOverlay) parts.Add(single ? "12:00" : "TIME 12:00");
        if (_settings.ShowStopwatchInOverlay) parts.Add(single ? "TMR 01:24.5" : "TMR  01:24.5");
        if (_settings.ShowMicMuteInOverlay) parts.Add("MIC MUTED");
        return parts.Count == 0 ? "(All metrics hidden)" : (single ? string.Join(" | ", parts) : string.Join("\n", parts));
    }

    private void ApplyThemeChange()
    {
        Services.AudioCueService.PlayClick(_settings.AudioFeedbackEnabled);
        SettingsChanged?.Invoke();
        Invalidate();
    }

    private static Color ResolveThermalColor(float tempC, Color normalAccent) =>
        tempC >= 85f ? Color.FromArgb(255, 255, 56, 72) : (tempC >= 72f ? Color.FromArgb(255, 250, 176, 30) : normalAccent);

    private static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        if (bounds.Width <= 0.5f || bounds.Height <= 0.5f)
        {
            path.AddRectangle(new RectangleF(bounds.X, bounds.Y, Math.Max(1f, bounds.Width), Math.Max(1f, bounds.Height)));
            return path;
        }

        float r = Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2f);
        if (r <= 0.5f)
        {
            path.AddRectangle(bounds);
            return path;
        }

        float d = r * 2f;
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private readonly record struct ClickTarget(Rectangle Bounds, Action OnClick);
}
