using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using HippoLay.Models;

namespace HippoLay.UI;

/// <summary>
/// Per-pixel alpha transparent, click-through, always-on-top Win32 layered window.
/// Renders crisp outlined + drop-shadowed text with zero background, border, or halo.
/// </summary>
public sealed class OverlayForm : Form
{
    private const int HotkeyIdToggleColor = 0x1001;
    private const int HotkeyIdToggleVisible = 0x1002;
    private const int HotkeyIdCycleCorner = 0x1003;
    private const int HotkeyIdToggleDashboard = 0x1004;
    private const int HotkeyIdScreenshot = 0x1005;
    private const int HotkeyIdMicMute = 0x1006;
    private const int HotkeyIdStopwatch = 0x1007;

    private string _lastRenderedKey = string.Empty;
    private float _cachedDpiY = 96f;
    private OverlaySettings? _boundSettings;

    public event Action? ToggleColorRequested;
    public event Action? ToggleVisibilityRequested;
    public event Action? CycleCornerRequested;
    public event Action? ToggleDashboardRequested;
    public event Action? ScreenshotRequested;
    public event Action? MicMuteRequested;
    public event Action? StopwatchToggleRequested;

    public OverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(1, 1);
        Location = new Point(0, 0);
        DoubleBuffered = false;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_LAYERED
                        | NativeMethods.WS_EX_TRANSPARENT
                        | NativeMethods.WS_EX_TOPMOST
                        | NativeMethods.WS_EX_TOOLWINDOW
                        | NativeMethods.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        ApplyHotkeyBindings(_boundSettings ?? new OverlaySettings());
        using Graphics g = Graphics.FromHwnd(Handle);
        _cachedDpiY = g.DpiY > 0 ? g.DpiY : 96f;
    }

    public void ApplyHotkeyBindings(OverlaySettings settings)
    {
        _boundSettings = settings;
        if (!IsHandleCreated || Handle == IntPtr.Zero) return;

        UnregisterAllHotkeys();
        BindSingle(HotkeyIdToggleColor, settings.HotkeyToggleColor);
        BindSingle(HotkeyIdToggleVisible, settings.HotkeyToggleHud);
        BindSingle(HotkeyIdCycleCorner, settings.HotkeyCycleCorner);
        BindSingle(HotkeyIdToggleDashboard, settings.HotkeyToggleDashboard);
        BindSingle(HotkeyIdScreenshot, settings.HotkeyScreenshot);
        BindSingle(HotkeyIdMicMute, settings.HotkeyMicMute);
        BindSingle(HotkeyIdStopwatch, settings.HotkeyStopwatch);
    }

    private void BindSingle(int id, int packedKeys)
    {
        if (Services.HotkeyHelper.ToWin32(packedKeys, out uint mods, out uint vk))
        {
            NativeMethods.RegisterHotKey(Handle, id, mods | NativeMethods.MOD_NOREPEAT, vk);
        }
    }

    private void UnregisterAllHotkeys()
    {
        if (Handle == IntPtr.Zero) return;
        NativeMethods.UnregisterHotKey(Handle, HotkeyIdToggleColor);
        NativeMethods.UnregisterHotKey(Handle, HotkeyIdToggleVisible);
        NativeMethods.UnregisterHotKey(Handle, HotkeyIdCycleCorner);
        NativeMethods.UnregisterHotKey(Handle, HotkeyIdToggleDashboard);
        NativeMethods.UnregisterHotKey(Handle, HotkeyIdScreenshot);
        NativeMethods.UnregisterHotKey(Handle, HotkeyIdMicMute);
        NativeMethods.UnregisterHotKey(Handle, HotkeyIdStopwatch);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterAllHotkeys();
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case NativeMethods.WM_NCHITTEST:
                m.Result = (IntPtr)NativeMethods.HTTRANSPARENT;
                return;

            case NativeMethods.WM_MOUSEACTIVATE:
                m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
                return;

            case NativeMethods.WM_HOTKEY:
                int id = m.WParam.ToInt32();
                if (id == HotkeyIdToggleColor)
                {
                    ToggleColorRequested?.Invoke();
                }
                else if (id == HotkeyIdToggleVisible)
                {
                    ToggleVisibilityRequested?.Invoke();
                }
                else if (id == HotkeyIdCycleCorner)
                {
                    CycleCornerRequested?.Invoke();
                }
                else if (id == HotkeyIdToggleDashboard)
                {
                    ToggleDashboardRequested?.Invoke();
                }
                else if (id == HotkeyIdScreenshot)
                {
                    ScreenshotRequested?.Invoke();
                }
                else if (id == HotkeyIdMicMute)
                {
                    MicMuteRequested?.Invoke();
                }
                else if (id == HotkeyIdStopwatch)
                {
                    StopwatchToggleRequested?.Invoke();
                }
                return;
        }

        base.WndProc(ref m);
    }

    public void EnsureTopMost()
    {
        if (!IsHandleCreated || !Visible)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            Handle,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE
            | NativeMethods.SWP_NOSIZE
            | NativeMethods.SWP_NOACTIVATE
            | NativeMethods.SWP_NOOWNERZORDER);
    }

    public void RenderOverlay(
        string text,
        OverlaySettings settings,
        bool forceRedraw = false,
        Screen? targetScreen = null,
        ReadOnlySpan<float> frameTimesMs = default)
    {
        if (!IsHandleCreated)
        {
            return;
        }

        if (!settings.Visible || (string.IsNullOrWhiteSpace(text) && !(settings.AdvancedHudEnabled && settings.ShowOverlayFrameGraph && frameTimesMs.Length >= 4)))
        {
            if (Visible)
            {
                Hide();
            }

            _lastRenderedKey = string.Empty;
            return;
        }

        Screen primary = targetScreen ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];
        Rectangle screenBounds = HudPlacementGeometry.GetViewport(primary.Bounds, settings.CenterHudOnUltrawide);
        Rectangle workArea = Rectangle.Intersect(primary.WorkingArea, screenBounds);
        if (workArea.IsEmpty) workArea = screenBounds;

        bool drawGraph = settings.ShowOverlayFrameGraph && frameTimesMs.Length >= 4;
        float lastFt = drawGraph ? frameTimesMs[^1] : 0f;

        Color textColor = settings.ResolveTextColor();
        string renderKey = $"{text}|{textColor.ToArgb()}|{settings.Corner}|{settings.UseCustomHudPosition}:{settings.HudOffsetX},{settings.HudOffsetY}|{settings.FontFamily}|{settings.FontSizePt}|{settings.MarginPx}|{settings.Opacity}|{settings.OverlayPillBackground}|{settings.OverlayTextOutline}|{drawGraph}:{frameTimesMs.Length}:{lastFt:0.0}|{screenBounds.Left},{screenBounds.Top},{screenBounds.Width}x{screenBounds.Height}|{workArea}";

        if (settings.AdvancedHudEnabled)
            renderKey += "|advanced|" + System.Text.Json.JsonSerializer.Serialize(settings.HudWidgets);
        if (!forceRedraw && renderKey == _lastRenderedKey && Visible)
        {
            return;
        }

        _lastRenderedKey = renderKey;

        if (settings.AdvancedHudEnabled)
        {
            RenderAdvanced(text, textColor, settings, screenBounds, drawGraph ? frameTimesMs : default);
            return;
        }

        using Bitmap bmp = CreateTextBitmap(text, textColor, settings, _cachedDpiY, drawGraph ? frameTimesMs : default);
        Point targetPos = ResolvePosition(bmp.Size, settings, screenBounds, workArea);

        if (!Visible)
        {
            Show();
        }

        ApplyLayeredBitmap(bmp, targetPos, settings.Opacity);
        EnsureTopMost();
    }

    internal static Point ResolvePosition(Size size, OverlaySettings settings, Rectangle viewport, Rectangle workArea)
        => settings.UseCustomHudPosition
            ? HudPlacementGeometry.ToScreen(new Point(settings.HudOffsetX, settings.HudOffsetY), size, viewport)
            : ComputeCornerPosition(size, settings.Corner, settings.MarginPx, viewport, workArea);

    // The placement editor uses this exact renderer rather than an approximation of the HUD.
    internal Bitmap CreatePlacementBitmap(string text, OverlaySettings settings)
    {
        float[] sampleGraph = [7f, 6.5f, 8f, 7f, 11f, 7.5f, 6f, 6.8f, 7.5f, 7f];
        return CreateTextBitmap(text, settings.ResolveTextColor(), settings, _cachedDpiY,
            settings.ShowOverlayFrameGraph ? sampleGraph : default, forceLeftAlign: true);
    }

    private static Bitmap CreateTextBitmap(
        string text,
        Color textColor,
        OverlaySettings settings,
        float dpiY,
        ReadOnlySpan<float> frameTimesMs = default,
        bool forceLeftAlign = false, float fontScale = 1f)
    {
        string[] lines = text.Split('\n');
        bool rightAlign = !forceLeftAlign && !settings.UseCustomHudPosition &&
            settings.Corner is OverlayCorner.TopRight or OverlayCorner.BottomRight;

        using FontFamily family = ResolveFontFamily(settings.FontFamily);
        FontStyle style = FontStyle.Bold;
        if (!family.IsStyleAvailable(style))
        {
            style = FontStyle.Regular;
        }

        const float padding = 6f;
        const float lineGap = 3f;

        float emSizePx = settings.FontSizePt * Math.Clamp(fontScale, .5f, 3f) * dpiY / 72f;
        float lineHeightPx = emSizePx * (family.GetLineSpacing(style) / (float)family.GetEmHeight(style));

        var lineWidths = new float[lines.Length];
        float maxLineWidth = 1f;

        using (var sf = (StringFormat)StringFormat.GenericTypographic.Clone())
        {
            sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

            for (int i = 0; i < lines.Length; i++)
            {
                using var measurePath = new GraphicsPath();
                measurePath.AddString(lines[i], family, (int)style, emSizePx, PointF.Empty, sf);
                RectangleF b = measurePath.GetBounds();
                lineWidths[i] = b.IsEmpty ? 0f : b.Right;
                if (lineWidths[i] > maxLineWidth)
                {
                    maxLineWidth = lineWidths[i];
                }
            }
        }

        bool hasGraph = frameTimesMs.Length >= 4;
        int graphExtraH = hasGraph ? 28 : 0;
        int textBlockH = (int)Math.Ceiling(lines.Length * lineHeightPx + Math.Max(0, lines.Length - 1) * lineGap);
        int minGraphW = hasGraph ? 136 : 8;
        int bmpWidth = Math.Max(minGraphW, (int)Math.Ceiling(maxLineWidth + padding * 2f + 2f));
        int bmpHeight = Math.Max(8, textBlockH + graphExtraH + (int)(padding * 2f + 2f));

        var bitmap = new Bitmap(bmpWidth, bmpHeight, PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        if (settings.OverlayPillBackground)
        {
            using var pillBg = new SolidBrush(Color.FromArgb(148, 10, 14, 20));
            using var pillPen = new Pen(Color.FromArgb(65, textColor), 1f);
            using var pillPath = new GraphicsPath();
            float r = 12f;
            var rect = new RectangleF(1f, 1f, bmpWidth - 2f, bmpHeight - 2f);
            pillPath.AddArc(rect.Left, rect.Top, r, r, 180, 90);
            pillPath.AddArc(rect.Right - r, rect.Top, r, r, 270, 90);
            pillPath.AddArc(rect.Right - r, rect.Bottom - r, r, r, 0, 90);
            pillPath.AddArc(rect.Left, rect.Bottom - r, r, r, 90, 90);
            pillPath.CloseFigure();
            g.FillPath(pillBg, pillPath);
            g.DrawPath(pillPen, pillPath);
        }

        using var outlinePen = new Pen(Color.FromArgb(230, 0, 0, 0), 2.2f)
        {
            LineJoin = LineJoin.Round
        };
        using var shadowBrush = new SolidBrush(Color.FromArgb(145, 0, 0, 0));
        using var textBrush = new SolidBrush(textColor);
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

        for (int i = 0; i < lines.Length; i++)
        {
            float x = rightAlign
                ? Math.Max(padding, bmpWidth - padding - lineWidths[i] - 1f)
                : padding;
            float y = padding + i * (lineHeightPx + lineGap);

            using var shadowPath = new GraphicsPath();
            shadowPath.AddString(lines[i], family, (int)style, emSizePx, new PointF(x + 1.3f, y + 1.3f), format);
            g.FillPath(shadowBrush, shadowPath);

            using var textPath = new GraphicsPath();
            textPath.AddString(lines[i], family, (int)style, emSizePx, new PointF(x, y), format);
            if (settings.OverlayTextOutline) g.DrawPath(outlinePen, textPath);
            g.FillPath(textBrush, textPath);
        }

        if (hasGraph)
        {
            var gRect = new RectangleF(padding, padding + textBlockH + 5f, bmpWidth - padding * 2f - 1f, 20f);
            float maxMs = 33.3f;
            for (int i = 0; i < frameTimesMs.Length; i++)
            {
                if (frameTimesMs[i] > maxMs) maxMs = Math.Min(100f, frameTimesMs[i]);
            }

            // Subtle 16.7ms (60 FPS) baseline guide
            float refY = gRect.Bottom - (16.67f / maxMs) * gRect.Height;
            using (var refPen = new Pen(Color.FromArgb(80, 0, 0, 0), 1f))
            using (var refLine = new Pen(Color.FromArgb(75, textColor), 1f) { DashStyle = DashStyle.Dot })
            {
                g.DrawLine(refPen, gRect.Left, refY + 1f, gRect.Right, refY + 1f);
                g.DrawLine(refLine, gRect.Left, refY, gRect.Right, refY);
            }

            var pts = new PointF[frameTimesMs.Length];
            for (int i = 0; i < frameTimesMs.Length; i++)
            {
                float px = gRect.Left + (i / (float)(frameTimesMs.Length - 1)) * gRect.Width;
                float py = gRect.Bottom - Math.Clamp(frameTimesMs[i] / maxMs, 0.04f, 1f) * gRect.Height;
                pts[i] = new PointF(px, py);
            }

            if (settings.OverlayTextOutline)
            {
                using var bgPen = new Pen(Color.FromArgb(220, 0, 0, 0), 3.0f) { LineJoin = LineJoin.Round };
                g.DrawLines(bgPen, pts);
            }
            using var fgPen = new Pen(textColor, 1.6f) { LineJoin = LineJoin.Round };
            g.DrawLines(fgPen, pts);
        }

        return bitmap;
    }

    private void RenderAdvanced(string text, Color color, OverlaySettings settings, Rectangle viewport, ReadOnlySpan<float> frameTimes)
    {
        var lines = text.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l))
            .GroupBy(l => l.Split(' ', 2)[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var items = new List<(Bitmap Bitmap, Rectangle Bounds)>();
        try
        {
            foreach (var widget in settings.HudWidgets ?? [])
            {
                if (!HudWidget.IsEnabled(widget.Id, settings) && widget.Id != "TMR") continue;
                string key = widget.Id;
                if (key == "GRAPH")
                {
                    if (frameTimes.Length < 4) continue;
                    Color graphColor = widget.ColorArgb.HasValue ? Color.FromArgb(widget.ColorArgb.Value) : color;
                    var graph = CreateTextBitmap("Frame time", graphColor, settings, _cachedDpiY, frameTimes, true, widget.Scale);
                    items.Add((graph, new Rectangle(HudWidget.Position(widget, viewport.Size, graph.Size), graph.Size)));
                    continue;
                }
                if (key == "GPU" && !lines.ContainsKey(key) && lines.ContainsKey("iGPU")) key = "iGPU";
                if (!lines.TryGetValue(key, out string? line)) continue;
                Color tint = widget.ColorArgb.HasValue ? Color.FromArgb(widget.ColorArgb.Value) : color;
                var bitmap = CreateTextBitmap(line, tint, settings, _cachedDpiY, forceLeftAlign: true, fontScale: widget.Scale);
                Point pos = HudWidget.Position(widget, viewport.Size, bitmap.Size);
                items.Add((bitmap, new Rectangle(pos, bitmap.Size)));
            }
            if (items.Count == 0) { Hide(); _lastRenderedKey = string.Empty; return; }
            Rectangle bounds = items.Select(i => i.Bounds).Aggregate(Rectangle.Union);
            using var composite = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(composite))
            {
                g.Clear(Color.Transparent);
                foreach (var item in items)
                    g.DrawImageUnscaled(item.Bitmap, item.Bounds.X - bounds.X, item.Bounds.Y - bounds.Y);
            }
            if (!Visible) Show();
            ApplyLayeredBitmap(composite, new Point(viewport.X + bounds.X, viewport.Y + bounds.Y), settings.Opacity);
            EnsureTopMost();
        }
        finally { foreach (var item in items) item.Bitmap.Dispose(); }
    }

    private static FontFamily ResolveFontFamily(string requestedName)
    {
        try
        {
            return new FontFamily(requestedName);
        }
        catch
        {
            try
            {
                return new FontFamily("Consolas");
            }
            catch
            {
                return new FontFamily(GenericFontFamilies.Monospace);
            }
        }
    }

    private static Point ComputeCornerPosition(
        Size size,
        OverlayCorner corner,
        int margin,
        Rectangle bounds,
        Rectangle workArea)
    {
        Point candidate = corner switch
        {
            OverlayCorner.TopLeft => new Point(bounds.Left + margin, bounds.Top + margin),
            OverlayCorner.TopRight => new Point(bounds.Right - size.Width - margin, bounds.Top + margin),
            OverlayCorner.BottomRight => new Point(workArea.Right - size.Width - margin, workArea.Bottom - size.Height - margin),
            OverlayCorner.BottomLeft => new Point(workArea.Left + margin, workArea.Bottom - size.Height - margin),
            _ => new Point(bounds.Left + margin, bounds.Top + margin)
        };
        Rectangle limit = corner is OverlayCorner.BottomLeft or OverlayCorner.BottomRight ? workArea : bounds;
        return new Point(Math.Clamp(candidate.X, limit.Left, Math.Max(limit.Left, limit.Right - size.Width)),
            Math.Clamp(candidate.Y, limit.Top, Math.Max(limit.Top, limit.Bottom - size.Height)));
    }

    private void ApplyLayeredBitmap(Bitmap bitmap, Point destination, byte opacity)
    {
        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

            var size = new NativeMethods.Size(bitmap.Width, bitmap.Height);
            var srcPoint = new NativeMethods.Point(0, 0);
            var dstPoint = new NativeMethods.Point(destination.X, destination.Y);
            var blend = new NativeMethods.BlendFunction
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = opacity,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(
                Handle,
                screenDc,
                ref dstPoint,
                ref size,
                memDc,
                ref srcPoint,
                0,
                ref blend,
                NativeMethods.ULW_ALPHA);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero)
            {
                NativeMethods.SelectObject(memDc, oldBitmap);
            }

            if (hBitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(hBitmap);
            }

            if (memDc != IntPtr.Zero)
            {
                NativeMethods.DeleteDC(memDc);
            }

            if (screenDc != IntPtr.Zero)
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }
}
