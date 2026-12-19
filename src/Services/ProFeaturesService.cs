using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using HippoLay.Models;

namespace HippoLay.Services;

public sealed record MatchRecapSnapshot(
    string GameName,
    TimeSpan Duration,
    int AvgFps,
    int OnePctLow,
    int PointOnePctLow,
    int MaxFps,
    float? PeakGpuTempC,
    float? PeakCpuTempC,
    float? PeakVramGb,
    float? PeakGpuPowerW,
    int? PrevSessionAvgFps,
    float[] FpsCurve,
    string? GpuName,
    string? CpuName,
    DateTime EndedAt
);

/// <summary>
/// Anti-cheat safe background Game-Boost: trims non-game browser/launcher working sets on game launch
/// and lowers background launcher helpers to BelowNormal CPU priority, restoring them on game exit.
/// Never opens or modifies the game process itself.
/// </summary>
public sealed class GameBoostService : IDisposable
{
    private static readonly string[] TrimTargets =
    [
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi",
        "steamwebhelper", "EpicWebHelper", "EADesktop", "Spotify"
    ];

    private static readonly string[] PriorityThrottleTargets =
    [
        "steamwebhelper", "EpicWebHelper", "EpicGamesLauncher",
        "EADesktop", "Battle.net", "GalaxyClient"
    ];

    private readonly Dictionary<int, ProcessPriorityClass> _savedPriorities = new();
    private bool _isBoosted;
    private int _boostedForGamePid;

    public bool IsActive => _isBoosted;
    public int LastFreedRamMb { get; private set; }

    public void Engage(int activeGamePid)
    {
        if (_isBoosted && _boostedForGamePid == activeGamePid) return;
        if (_isBoosted) Restore();

        _isBoosted = true;
        _boostedForGamePid = activeGamePid;
        int ownPid = Environment.ProcessId;

        _ = Task.Run(() =>
        {
            long beforeAvail = ReadAvailPhys();
            foreach (string target in TrimTargets)
            {
                foreach (Process p in Process.GetProcessesByName(target))
                {
                    try
                    {
                        if (p.Id <= 4 || p.Id == ownPid || p.Id == activeGamePid) continue;
                        IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_SET_QUOTA, false, p.Id);
                        if (h != IntPtr.Zero)
                        {
                            try { NativeMethods.EmptyWorkingSet(h); }
                            finally { NativeMethods.CloseHandle(h); }
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }

            lock (_savedPriorities)
            {
                foreach (string target in PriorityThrottleTargets)
                {
                    foreach (Process p in Process.GetProcessesByName(target))
                    {
                        try
                        {
                            if (p.Id <= 4 || p.Id == ownPid || p.Id == activeGamePid) continue;
                            ProcessPriorityClass orig = p.PriorityClass;
                            if (orig is ProcessPriorityClass.Normal or ProcessPriorityClass.AboveNormal)
                            {
                                _savedPriorities[p.Id] = orig;
                                p.PriorityClass = ProcessPriorityClass.BelowNormal;
                            }
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                }
            }

            long afterAvail = ReadAvailPhys();
            LastFreedRamMb = (int)Math.Max(0, (afterAvail - beforeAvail) / (1024L * 1024L));
        });
    }

    public void Restore()
    {
        if (!_isBoosted) return;
        _isBoosted = false;
        _boostedForGamePid = 0;

        lock (_savedPriorities)
        {
            foreach ((int pid, ProcessPriorityClass orig) in _savedPriorities)
            {
                try
                {
                    using Process p = Process.GetProcessById(pid);
                    p.PriorityClass = orig;
                }
                catch { }
            }
            _savedPriorities.Clear();
        }
    }

    public void Dispose() => Restore();

    private static long ReadAvailPhys()
    {
        var st = new NativeMethods.MemoryStatusEx
        {
            dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MemoryStatusEx>()
        };
        return NativeMethods.GlobalMemoryStatusEx(ref st) ? (long)st.ullAvailPhys : 0L;
    }
}

/// <summary>
/// Tracks per-game match statistics and generates a post-game MatchRecapSnapshot when the game closes.
/// </summary>
public sealed class MatchSessionTracker
{
    private readonly List<int> _fpsSamples = new(512);
    private readonly Dictionary<string, int> _lastAvgByGame = new(StringComparer.OrdinalIgnoreCase);
    private string _activeGame = string.Empty;
    private DateTime _startedUtc;
    private int _lastOnePctLow;
    private int _lastPointOnePctLow;
    private int _maxFps;
    private float? _peakGpuTemp;
    private float? _peakCpuTemp;
    private float? _peakVramGb;
    private float? _peakGpuPowerW;
    private string? _gpuName;
    private string? _cpuName;

    public MatchRecapSnapshot? LatestRecap { get; private set; }

    public void RecordTick(string? activeGameExe, SystemMetrics m)
    {
        string gameName = string.IsNullOrWhiteSpace(activeGameExe)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(activeGameExe);

        if (!string.IsNullOrEmpty(_activeGame) &&
            !string.Equals(_activeGame, gameName, StringComparison.OrdinalIgnoreCase))
        {
            FinalizeActiveSession();
        }

        if (string.IsNullOrEmpty(gameName))
        {
            return;
        }

        if (string.IsNullOrEmpty(_activeGame))
        {
            _activeGame = gameName;
            _startedUtc = DateTime.UtcNow;
            _fpsSamples.Clear();
            _lastOnePctLow = 0;
            _lastPointOnePctLow = 0;
            _maxFps = 0;
            _peakGpuTemp = null;
            _peakCpuTemp = null;
            _peakVramGb = null;
            _peakGpuPowerW = null;
        }

        _gpuName = m.GpuName ?? _gpuName;
        _cpuName = m.CpuName ?? _cpuName;

        if (m.Fps is > 0 and int f)
        {
            if (_fpsSamples.Count >= 3600) _fpsSamples.RemoveAt(0);
            _fpsSamples.Add(f);
            if (f > _maxFps) _maxFps = f;
        }
        if (m.OnePctLowFps is > 0 and int l1) _lastOnePctLow = l1;
        if (m.PointOnePctLowFps is > 0 and int l01) _lastPointOnePctLow = l01;
        if (m.GpuTempC is float gt && (!_peakGpuTemp.HasValue || gt > _peakGpuTemp.Value)) _peakGpuTemp = gt;
        if (m.CpuTempC is float ct && (!_peakCpuTemp.HasValue || ct > _peakCpuTemp.Value)) _peakCpuTemp = ct;
        if (m.GpuVramUsedGb is float vr && (!_peakVramGb.HasValue || vr > _peakVramGb.Value)) _peakVramGb = vr;
        if (m.GpuPowerW is float pw && (!_peakGpuPowerW.HasValue || pw > _peakGpuPowerW.Value)) _peakGpuPowerW = pw;
    }

    public MatchRecapSnapshot? FlushOnGameExit()
    {
        return FinalizeActiveSession();
    }

    private MatchRecapSnapshot? FinalizeActiveSession()
    {
        if (string.IsNullOrEmpty(_activeGame) || _fpsSamples.Count < 6)
        {
            _activeGame = string.Empty;
            _fpsSamples.Clear();
            return null;
        }

        TimeSpan dur = DateTime.UtcNow - _startedUtc;
        int avg = (int)Math.Round(_fpsSamples.Average());
        int[] sorted = _fpsSamples.ToArray();
        Array.Sort(sorted);
        int p1 = _lastOnePctLow > 0 ? _lastOnePctLow : sorted[Math.Max(0, (int)(sorted.Length * 0.01))];
        int p01 = _lastPointOnePctLow > 0 ? _lastPointOnePctLow : sorted[0];

        int? prevAvg = _lastAvgByGame.TryGetValue(_activeGame, out int pa) ? pa : TryReadPrevCsvAvg(_activeGame);
        _lastAvgByGame[_activeGame] = avg;

        // Downsample curve to max 64 points for sleek recap/card sparkline
        int step = Math.Max(1, _fpsSamples.Count / 64);
        var curve = new List<float>(64);
        for (int i = 0; i < _fpsSamples.Count; i += step) curve.Add(_fpsSamples[i]);

        var recap = new MatchRecapSnapshot(
            GameName: _activeGame,
            Duration: dur,
            AvgFps: avg,
            OnePctLow: p1,
            PointOnePctLow: p01,
            MaxFps: _maxFps,
            PeakGpuTempC: _peakGpuTemp,
            PeakCpuTempC: _peakCpuTemp,
            PeakVramGb: _peakVramGb,
            PeakGpuPowerW: _peakGpuPowerW,
            PrevSessionAvgFps: prevAvg,
            FpsCurve: curve.ToArray(),
            GpuName: _gpuName,
            CpuName: _cpuName,
            EndedAt: DateTime.Now
        );

        LatestRecap = recap;
        _activeGame = string.Empty;
        _fpsSamples.Clear();
        return recap;
    }

    private static int? TryReadPrevCsvAvg(string gameName)
    {
        try
        {
            if (!Directory.Exists(BenchmarkLogger.BenchmarkDirectory)) return null;
            string safe = string.Concat(gameName.Split(Path.GetInvalidFileNameChars()));
            string? latestCsv = Directory.GetFiles(BenchmarkLogger.BenchmarkDirectory, $"{safe}_*.csv")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (latestCsv is null) return null;

            foreach (string line in File.ReadLines(latestCsv))
            {
                if (line.StartsWith("# Summary AvgFPS=", StringComparison.OrdinalIgnoreCase))
                {
                    string numPart = line["# Summary AvgFPS=".Length..].Split(',')[0].Trim();
                    if (int.TryParse(numPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) && val > 0)
                    {
                        return val;
                    }
                }
            }
        }
        catch { }
        return null;
    }
}

/// <summary>
/// Renders a shareable 780x420 PNG Benchmark Telemetry Card to Clipboard & Pictures\HippoLay Captures.
/// </summary>
public static class BenchmarkCardRenderer
{
    public static string? RenderAndCopyToClipboard(
        SystemMetrics live,
        MatchRecapSnapshot? recap,
        float[] liveCurve,
        int sessionAvg,
        int session1Pct,
        int session01Pct,
        int sessionMax,
        TimeSpan uptime,
        DashboardPalette palette)
    {
        try
        {
            const int W = 780;
            const int H = 420;
            using var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                using var bg = new LinearGradientBrush(new Rectangle(0, 0, W, H),
                    Color.FromArgb(255, 10, 14, 22), Color.FromArgb(255, 16, 22, 34), 135f);
                g.FillRectangle(bg, 0, 0, W, H);

                // Accent glow header bar
                using var topBar = new LinearGradientBrush(new Rectangle(0, 0, W, 4), palette.Primary, palette.Secondary, 0f);
                g.FillRectangle(topBar, 0, 0, W, 4);

                using var borderPen = new Pen(Color.FromArgb(90, palette.Primary), 1.5f);
                g.DrawRectangle(borderPen, 1, 1, W - 3, H - 3);

                string game = recap?.GameName
                    ?? (!string.IsNullOrWhiteSpace(live.ActiveProcessName) ? Path.GetFileNameWithoutExtension(live.ActiveProcessName) : "Live System Session");
                TimeSpan dur = recap?.Duration ?? uptime;
                int avgFps = recap?.AvgFps ?? (sessionAvg > 0 ? sessionAvg : (live.Fps ?? 0));
                int low1 = recap?.OnePctLow ?? (session1Pct > 0 ? session1Pct : (live.OnePctLowFps ?? 0));
                int low01 = recap?.PointOnePctLow ?? (session01Pct > 0 ? session01Pct : (live.PointOnePctLowFps ?? 0));
                int maxFps = recap?.MaxFps ?? sessionMax;
                float? gpuT = recap?.PeakGpuTempC ?? live.GpuTempC;
                float? cpuT = recap?.PeakCpuTempC ?? live.CpuTempC;
                float? vram = recap?.PeakVramGb ?? live.GpuVramUsedGb;
                float? pwr = recap?.PeakGpuPowerW ?? live.GpuPowerW;
                string gpuName = recap?.GpuName ?? live.GpuName ?? "GPU";
                string cpuName = recap?.CpuName ?? live.CpuName ?? "CPU";
                float[] curve = (recap is { FpsCurve.Length: > 2 }) ? recap.FpsCurve : liveCurve;

                using var brandFont = new Font("Arial", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var titleFont = new Font("Arial", 26f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var subFont = new Font("Arial", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var heroFont = new Font("Arial", 54f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var statLblFont = new Font("Arial", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var statValFont = new Font("Arial", 20f, FontStyle.Bold, GraphicsUnit.Pixel);

                using var primBrush = new SolidBrush(palette.Primary);
                using var secBrush = new SolidBrush(palette.Secondary);
                using var mutedBrush = new SolidBrush(Color.FromArgb(150, 168, 190));

                string ver = $"HIPPOLAY v{UpdateService.CurrentVersion.Major}.{UpdateService.CurrentVersion.Minor}.{UpdateService.CurrentVersion.Build}  \u00B7  BENCHMARK REPORT";
                g.DrawString(ver, brandFont, primBrush, 28, 22);
                g.DrawString(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), subFont, mutedBrush, W - 148, 23);

                g.DrawString(game.ToUpperInvariant(), titleFont, Brushes.White, 28, 46);
                g.DrawString($"SESSION {dur:hh\\:mm\\:ss}  \u00B7  {gpuName}  \u00B7  {cpuName}", subFont, mutedBrush, 28, 80);

                // Left Hero FPS Card
                var heroRect = new Rectangle(28, 112, 230, 168);
                FillCard(g, heroRect);
                g.DrawString("AVERAGE FPS", statLblFont, mutedBrush, heroRect.Left + 18, heroRect.Top + 16);
                g.DrawString(avgFps > 0 ? avgFps.ToString(CultureInfo.InvariantCulture) : "--", heroFont, primBrush, heroRect.Left + 14, heroRect.Top + 36);
                string ft = avgFps > 0 ? $"{(1000.0 / avgFps).ToString("0.0", CultureInfo.InvariantCulture)} ms avg" : "IDLE";
                if (recap?.PrevSessionAvgFps is > 0 and int prev)
                {
                    int diff = avgFps - prev;
                    ft += diff >= 0 ? $"  (+{diff} vs prev)" : $"  ({diff} vs prev)";
                }
                g.DrawString(ft, subFont, secBrush, heroRect.Left + 18, heroRect.Bottom - 30);

                // Right Sparkline Graph Card
                var graphRect = new Rectangle(274, 112, W - 302, 168);
                FillCard(g, graphRect);
                g.DrawString("FRAME RATE STABILITY", statLblFont, mutedBrush, graphRect.Left + 18, graphRect.Top + 16);
                string pills = $"1% LOW: {(low1 > 0 ? low1 : "--")}   \u00B7   0.1% LOW: {(low01 > 0 ? low01 : "--")}   \u00B7   PEAK: {(maxFps > 0 ? maxFps : "--")}";
                g.DrawString(pills, subFont, Brushes.White, graphRect.Left + 190, graphRect.Top + 15);

                if (curve.Length >= 2)
                {
                    var plot = new RectangleF(graphRect.Left + 18, graphRect.Top + 44, graphRect.Width - 36, graphRect.Height - 60);
                    float maxV = Math.Max(60f, curve.Max() * 1.12f);
                    var pts = new PointF[curve.Length];
                    for (int i = 0; i < curve.Length; i++)
                    {
                        float px = plot.Left + (i / (float)(curve.Length - 1)) * plot.Width;
                        float py = plot.Bottom - Math.Clamp(curve[i] / maxV, 0f, 1f) * plot.Height;
                        pts[i] = new PointF(px, py);
                    }

                    using var areaPath = new GraphicsPath();
                    areaPath.AddLines(pts);
                    areaPath.AddLine(pts[^1].X, plot.Bottom, pts[0].X, plot.Bottom);
                    areaPath.CloseFigure();
                    using var fillGrad = new LinearGradientBrush(plot, Color.FromArgb(75, palette.Primary), Color.FromArgb(4, palette.Primary), 90f);
                    g.FillPath(fillGrad, areaPath);

                    using var linePen = new Pen(palette.Primary, 2.2f);
                    g.DrawLines(linePen, pts);
                }

                // Bottom 4 Hardware Summary Tiles
                int tileW = (W - 56 - 36) / 4;
                (string Label, string Val)[] tiles =
                [
                    ("GPU PEAK TEMP", gpuT.HasValue ? $"{Math.Round(gpuT.Value):0}\u00B0C" : "--"),
                    ("CPU PEAK TEMP", cpuT.HasValue ? $"{Math.Round(cpuT.Value):0}\u00B0C" : "--"),
                    ("VRAM USAGE", vram.HasValue ? $"{vram.Value.ToString("0.0", CultureInfo.InvariantCulture)} GB" : "--"),
                    ("GPU POWER", pwr.HasValue ? $"{Math.Round(pwr.Value):0} W" : "--")
                ];
                for (int i = 0; i < 4; i++)
                {
                    var tr = new Rectangle(28 + i * (tileW + 12), 296, tileW, 92);
                    FillCard(g, tr);
                    g.DrawString(tiles[i].Label, statLblFont, mutedBrush, tr.Left + 16, tr.Top + 16);
                    g.DrawString(tiles[i].Val, statValFont, Brushes.White, tr.Left + 16, tr.Top + 42);
                }
            }

            Clipboard.SetImage(bmp);

            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "HippoLay Captures");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"HippoLay_BenchmarkCard_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            bmp.Save(file, ImageFormat.Png);
            return file;
        }
        catch (Exception ex)
        {
            AppLogger.Error("BenchmarkCardRenderer", ex);
            return null;
        }
    }

    private static void FillCard(Graphics g, Rectangle r)
    {
        using var bg = new SolidBrush(Color.FromArgb(220, 20, 26, 38));
        using var pen = new Pen(Color.FromArgb(255, 36, 44, 60), 1f);
        g.FillRectangle(bg, r);
        g.DrawRectangle(pen, r);
    }
}

/// <summary>
/// Shareable Crosshair Pro import/export code serializer (e.g. HLX-1-12-3-2-1-1-00FF6E).
/// </summary>
public static class CrosshairCodeHelper
{
    public static string ExportCode(OverlaySettings s)
    {
        Color c = Color.FromArgb(s.CrosshairColorArgb);
        return string.Create(CultureInfo.InvariantCulture,
            $"HLX-{(int)s.CrosshairStyle}-{s.CrosshairSizePx}-{s.CrosshairGapPx}-{s.CrosshairThicknessPx}-{(s.CrosshairCenterDot ? 1 : 0)}-{(s.CrosshairOutline ? 1 : 0)}-{c.R:X2}{c.G:X2}{c.B:X2}");
    }

    public static bool TryImportCode(string? raw, OverlaySettings s)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string[] parts = raw.Trim().Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 8 || !parts[0].Equals("HLX", StringComparison.OrdinalIgnoreCase)) return false;

        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int style) ||
            style < 0 || style > (int)CrosshairStyle.TShape) return false;
        if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int size)) return false;
        if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int gap)) return false;
        if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int thick)) return false;
        if (!int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dot)) return false;
        if (!int.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int outline)) return false;
        if (parts[7].Length != 6 || !int.TryParse(parts[7], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)) return false;

        s.CrosshairStyle = (CrosshairStyle)style;
        s.CrosshairSizePx = Math.Clamp(size, 4, 36);
        s.CrosshairGapPx = Math.Clamp(gap, 0, 16);
        s.CrosshairThicknessPx = Math.Clamp(thick, 1, 6);
        s.CrosshairCenterDot = dot != 0;
        s.CrosshairOutline = outline != 0;
        s.CrosshairColorArgb = unchecked((int)(0xFF000000u | (uint)rgb));
        s.CrosshairEnabled = true;
        return true;
    }
}

/// <summary>
/// Converts packed WinForms Keys (modifiers + keycode) to Win32 RegisterHotKey flags & readable labels.
/// </summary>
public static class HotkeyHelper
{
    public static bool ToWin32(int packedKeys, out uint fsModifiers, out uint vk)
    {
        fsModifiers = 0;
        vk = 0;
        if (packedKeys <= 0) return false;

        Keys k = (Keys)packedKeys;
        Keys code = k & Keys.KeyCode;
        if (code is Keys.None or Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
        {
            return false;
        }

        if ((k & Keys.Alt) != 0) fsModifiers |= NativeMethods.MOD_ALT;
        if ((k & Keys.Control) != 0) fsModifiers |= NativeMethods.MOD_CONTROL;
        if ((k & Keys.Shift) != 0) fsModifiers |= NativeMethods.MOD_SHIFT;
        vk = (uint)code;
        return true;
    }

    public static string Format(int packedKeys)
    {
        if (packedKeys <= 0) return "None";
        Keys k = (Keys)packedKeys;
        Keys code = k & Keys.KeyCode;
        var parts = new List<string>(4);
        if ((k & Keys.Control) != 0) parts.Add("Ctrl");
        if ((k & Keys.Shift) != 0) parts.Add("Shift");
        if ((k & Keys.Alt) != 0) parts.Add("Alt");
        string keyName = code switch
        {
            >= Keys.D0 and <= Keys.D9 => ((int)(code - Keys.D0)).ToString(CultureInfo.InvariantCulture),
            Keys.Oemtilde => "`",
            Keys.OemMinus => "-",
            Keys.Oemplus => "=",
            _ => code.ToString()
        };
        parts.Add(keyName);
        return string.Join("+", parts);
    }

    public static void ResetDefaults(OverlaySettings s)
    {
        s.HotkeyToggleColor = (int)(Keys.Control | Keys.Shift | Keys.F9);
        s.HotkeyToggleHud = (int)(Keys.Control | Keys.Shift | Keys.F10);
        s.HotkeyCycleCorner = (int)(Keys.Control | Keys.Shift | Keys.F11);
        s.HotkeyToggleDashboard = (int)(Keys.Control | Keys.Shift | Keys.F12);
        s.HotkeyScreenshot = (int)(Keys.Control | Keys.Shift | Keys.F8);
        s.HotkeyMicMute = (int)(Keys.Control | Keys.Shift | Keys.M);
        s.HotkeyStopwatch = (int)(Keys.Control | Keys.Shift | Keys.T);
    }
}
