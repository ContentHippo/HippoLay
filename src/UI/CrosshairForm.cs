using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using HippoLay.Models;

namespace HippoLay.UI;

/// <summary>
/// Click-through, always-on-top center-screen custom crosshair rendered via UpdateLayeredWindow.
/// Zero CPU usage when static (only re-renders when crosshair settings change).
/// </summary>
public sealed class CrosshairForm : Form
{
    private string _lastKey = string.Empty;

    public CrosshairForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Enabled = false;
        Size = new Size(1, 1);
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
                       | NativeMethods.WS_EX_NOACTIVATE
                       | NativeMethods.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public void RenderCrosshair(bool visible, OverlaySettings settings, Screen? targetScreen = null)
    {
        if (!visible || !settings.CrosshairEnabled)
        {
            if (Visible)
            {
                Hide();
            }
            _lastKey = string.Empty;
            return;
        }

        Screen primary = targetScreen ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];
        Rectangle sb = primary.Bounds;
        string key = $"{settings.CrosshairStyle}|{settings.CrosshairColorArgb}|{settings.CrosshairSizePx}|{settings.CrosshairGapPx}|{settings.CrosshairThicknessPx}|{settings.CrosshairCenterDot}|{settings.CrosshairOutline}|{sb.Left},{sb.Top},{sb.Width}x{sb.Height}";

        if (key == _lastKey && Visible)
        {
            return;
        }

        _lastKey = key;

        int boxSize = Math.Clamp((settings.CrosshairSizePx + settings.CrosshairGapPx) * 4 + 24, 56, 160);
        using var bmp = new Bitmap(boxSize, boxSize, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            DrawCrosshairGraphic(g, new RectangleF(0, 0, boxSize, boxSize), settings);
        }

        var pos = new Point(sb.Left + (sb.Width - boxSize) / 2, sb.Top + (sb.Height - boxSize) / 2);
        if (!Visible) Show();
        ApplyLayeredBitmap(bmp, pos);
        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    public static void DrawCrosshairGraphic(Graphics g, RectangleF bounds, OverlaySettings settings)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        float cx = bounds.Left + bounds.Width / 2f;
        float cy = bounds.Top + bounds.Height / 2f;
        float arm = Math.Clamp(settings.CrosshairSizePx, 4, 32);
        float gap = Math.Clamp(settings.CrosshairGapPx, 0, 16);
        float thick = Math.Clamp(settings.CrosshairThicknessPx, 1, 6);
        bool outline = settings.CrosshairOutline;
        Color col = Color.FromArgb(255, Color.FromArgb(settings.CrosshairColorArgb));

        using var outlinePen = new Pen(Color.FromArgb(220, 0, 0, 0), thick + 2f) { StartCap = LineCap.Square, EndCap = LineCap.Square };
        using var mainPen = new Pen(col, thick) { StartCap = LineCap.Square, EndCap = LineCap.Square };
        using var outlineBrush = new SolidBrush(Color.FromArgb(220, 0, 0, 0));
        using var mainBrush = new SolidBrush(col);

        switch (settings.CrosshairStyle)
        {
            case CrosshairStyle.Dot:
            {
                float r = Math.Max(1.8f, thick * 0.8f + arm * 0.14f);
                if (outline) g.FillEllipse(outlineBrush, cx - r - 1f, cy - r - 1f, (r + 1f) * 2f, (r + 1f) * 2f);
                g.FillEllipse(mainBrush, cx - r, cy - r, r * 2f, r * 2f);
                break;
            }
            case CrosshairStyle.CircleDot:
            {
                float cr = Math.Max(4f, arm * 0.85f + gap * 0.5f);
                if (outline) g.DrawEllipse(outlinePen, cx - cr, cy - cr, cr * 2f, cr * 2f);
                g.DrawEllipse(mainPen, cx - cr, cy - cr, cr * 2f, cr * 2f);
                break;
            }
            case CrosshairStyle.Chevron:
            {
                PointF[] pts =
                [
                    new(cx - arm * 0.75f, cy + arm * 0.6f),
                    new(cx, cy),
                    new(cx + arm * 0.75f, cy + arm * 0.6f)
                ];
                if (outline) g.DrawLines(outlinePen, pts);
                g.DrawLines(mainPen, pts);
                break;
            }
            case CrosshairStyle.TShape:
            {
                if (outline)
                {
                    g.DrawLine(outlinePen, cx - gap - arm, cy, cx - gap, cy);
                    g.DrawLine(outlinePen, cx + gap, cy, cx + gap + arm, cy);
                    g.DrawLine(outlinePen, cx, cy + gap, cx, cy + gap + arm);
                }
                g.DrawLine(mainPen, cx - gap - arm, cy, cx - gap, cy);
                g.DrawLine(mainPen, cx + gap, cy, cx + gap + arm, cy);
                g.DrawLine(mainPen, cx, cy + gap, cx, cy + gap + arm);
                break;
            }
            default: // Cross
            {
                if (outline)
                {
                    g.DrawLine(outlinePen, cx - gap - arm, cy, cx - gap, cy);
                    g.DrawLine(outlinePen, cx + gap, cy, cx + gap + arm, cy);
                    g.DrawLine(outlinePen, cx, cy - gap - arm, cx, cy - gap);
                    g.DrawLine(outlinePen, cx, cy + gap, cx, cy + gap + arm);
                }
                g.DrawLine(mainPen, cx - gap - arm, cy, cx - gap, cy);
                g.DrawLine(mainPen, cx + gap, cy, cx + gap + arm, cy);
                g.DrawLine(mainPen, cx, cy - gap - arm, cx, cy - gap);
                g.DrawLine(mainPen, cx, cy + gap, cx, cy + gap + arm);
                break;
            }
        }

        if (settings.CrosshairCenterDot && settings.CrosshairStyle != CrosshairStyle.Dot)
        {
            float dr = Math.Max(1.3f, thick * 0.65f);
            if (outline) g.FillEllipse(outlineBrush, cx - dr - 0.9f, cy - dr - 0.9f, (dr + 0.9f) * 2f, (dr + 0.9f) * 2f);
            g.FillEllipse(mainBrush, cx - dr, cy - dr, dr * 2f, dr * 2f);
        }
    }

    private void ApplyLayeredBitmap(Bitmap bitmap, Point destination)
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
            var source = new NativeMethods.Point(0, 0);
            var topPos = new NativeMethods.Point(destination.X, destination.Y);
            var blend = new NativeMethods.BlendFunction
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, memDc, ref source, 0, ref blend, NativeMethods.ULW_ALPHA);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) NativeMethods.DeleteObject(hBitmap);
            NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
