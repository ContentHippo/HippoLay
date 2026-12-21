using System.Drawing;
using System.Drawing.Drawing2D;

namespace HippoLay.UI;

/// <summary>Measures the entire label and reduces its font to fit the actual pixel bounds.</summary>
internal static class ResponsiveText
{
    internal static float FitScale(SizeF measured, SizeF available)
    {
        if (available.Width <= 0 || available.Height <= 0) return 0f;
        return Math.Clamp(Math.Min(available.Width / Math.Max(1f, measured.Width),
            available.Height / Math.Max(1f, measured.Height)), 0f, 1f);
    }

    internal static void Draw(Graphics g, string? text, Font preferred, Brush brush, RectangleF bounds, StringFormat? format = null)
    {
        if (string.IsNullOrEmpty(text) || bounds.Width <= 2 || bounds.Height <= 2) return;
        using var drawFormat = new StringFormat(StringFormat.GenericTypographic);
        drawFormat.Alignment = format?.Alignment ?? StringAlignment.Near;
        drawFormat.LineAlignment = format?.LineAlignment ?? StringAlignment.Near;
        drawFormat.Trimming = StringTrimming.None;
        drawFormat.FormatFlags |= StringFormatFlags.NoWrap;
        drawFormat.FormatFlags &= ~(StringFormatFlags.LineLimit | StringFormatFlags.NoClip);

        // Measure at the original font size instead of letting DrawString silently ellipsize.
        using var measureFormat = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near };
        measureFormat.FormatFlags |= StringFormatFlags.NoWrap;
        SizeF Measure(Font font)
        {
            SizeF measured = g.MeasureString(text, font, new SizeF(100000f, 100000f), measureFormat);
            return new SizeF(measured.Width + 1f, Math.Max(measured.Height, font.GetHeight(g)) + 1f);
        }

        Font current = preferred;
        Font? fitted = null;
        try
        {
            float size = preferred.Unit == GraphicsUnit.Pixel ? preferred.Size : preferred.SizeInPoints * g.DpiY / 72f;
            // Re-measure after scaling because font hinting and rounding are nonlinear.
            for (int i = 0; i < 4; i++)
            {
                float scale = FitScale(Measure(current), bounds.Size);
                if (scale >= .999f) break;
                size = Math.Max(.75f, size * scale * .985f);
                var next = new Font(preferred.FontFamily, size, preferred.Style, GraphicsUnit.Pixel);
                fitted?.Dispose();
                fitted = next;
                current = fitted;
            }

            GraphicsState saved = g.Save();
            try
            {
                g.SetClip(bounds, CombineMode.Intersect);
                g.DrawString(text, current, brush, bounds, drawFormat);
            }
            finally { g.Restore(saved); }
        }
        finally { fitted?.Dispose(); }
    }
}
