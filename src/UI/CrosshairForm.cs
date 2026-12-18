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
        string key = $"{settings.CrosshairStyle}|{settings.CrosshairColorArgb}|{settings.CrosshairSizePx}|{sb.Left},{sb.Top},{sb.Width}x{sb.Height}";

        if (key == _lastKey && Visible)
        {
            return;
        }

        _lastKey = key;

        int boxSize = Math.Clamp(settings.CrosshairSizePx * 4 + 16, 48, 128);
        using var bmp = new Bitmap(boxSize, boxSize, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float cx = boxSize / 2f;
            float cy = boxSize / 2f;
            float arm = Math.Clamp(settings.CrosshairSizePx, 4, 24);
            float gap = Math.Max(2f, arm * 0.32f);
            Color col = Color.FromArgb(255, Color.FromArgb(settings.CrosshairColorArgb));

            using var outlinePen = new Pen(Color.FromArgb(215, 0, 0, 0), 3.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var mainPen = new Pen(col, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var outlineBrush = new SolidBrush(Color.FromArgb(215, 0, 0, 0));
            using var mainBrush = new SolidBrush(col);

            switch (settings.CrosshairStyle)
            {
                case CrosshairStyle.Dot:
                {
                    float r = Math.Max(2.5f, arm * 0.25f);
                    g.FillEllipse(outlineBrush, cx - r - 1f, cy - r - 1f, (r + 1f) * 2f, (r + 1f) * 2f);
                    g.FillEllipse(mainBrush, cx - r, cy - r, r * 2f, r * 2f);
                    break;
                }
                case CrosshairStyle.CircleDot:
                {
                    float cr = arm;
                    g.DrawEllipse(outlinePen, cx - cr, cy - cr, cr * 2f, cr * 2f);
                    g.DrawEllipse(mainPen, cx - cr, cy - cr, cr * 2f, cr * 2f);
                    g.FillEllipse(outlineBrush, cx - 2.5f, cy - 2.5f, 5f, 5f);
                    g.FillEllipse(mainBrush, cx - 1.6f, cy - 1.6f, 3.2f, 3.2f);
                    break;
                }
                case CrosshairStyle.Chevron:
                {
                    PointF[] pts =
                    [
                        new(cx - arm * 0.7f, cy + arm * 0.55f),
                        new(cx, cy),
                        new(cx + arm * 0.7f, cy + arm * 0.55f)
                    ];
                    g.DrawLines(outlinePen, pts);
                    g.DrawLines(mainPen, pts);
                    break;
                }
                default: // Cross
                {
                    g.DrawLine(outlinePen, cx - gap - arm, cy, cx - gap, cy);
                    g.DrawLine(outlinePen, cx + gap, cy, cx + gap + arm, cy);
                    g.DrawLine(outlinePen, cx, cy - gap - arm, cx, cy - gap);
                    g.DrawLine(outlinePen, cx, cy + gap, cx, cy + gap + arm);

                    g.DrawLine(mainPen, cx - gap - arm, cy, cx - gap, cy);
                    g.DrawLine(mainPen, cx + gap, cy, cx + gap + arm, cy);
                    g.DrawLine(mainPen, cx, cy - gap - arm, cx, cy - gap);
                    g.DrawLine(mainPen, cx, cy + gap, cx, cy + gap + arm);

                    g.FillEllipse(mainBrush, cx - 1.2f, cy - 1.2f, 2.4f, 2.4f);
                    break;
                }
            }
        }

        var pos = new Point(sb.Left + (sb.Width - boxSize) / 2, sb.Top + (sb.Height - boxSize) / 2);
        if (!Visible) Show();
        ApplyLayeredBitmap(bmp, pos);
        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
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
