using System.Drawing;

namespace HippoLay.Models;

/// <summary>Physical screen coordinate conversions shared by the editor and live HUD.</summary>
public static class HudPlacementGeometry
{
    public static Rectangle GetViewport(Rectangle monitor, bool centerOnUltrawide)
    {
        if (!centerOnUltrawide || monitor.Width <= monitor.Height * (16f / 9f)) return monitor;
        int width = Math.Max(1, (int)(monitor.Height * (16f / 9f)));
        return new Rectangle(monitor.Left + (monitor.Width - width) / 2, monitor.Top, width, monitor.Height);
    }

    public static Point ClampOffset(Point offset, Size hud, Rectangle viewport) => new(
        Math.Clamp(offset.X, 0, Math.Max(0, viewport.Width - hud.Width)),
        Math.Clamp(offset.Y, 0, Math.Max(0, viewport.Height - hud.Height)));

    public static Point ToScreen(Point offset, Size hud, Rectangle viewport)
    {
        Point clamped = ClampOffset(offset, hud, viewport);
        return new Point(viewport.Left + clamped.X, viewport.Top + clamped.Y);
    }

    public static Point FromScreen(Point location, Size hud, Rectangle viewport) => ClampOffset(
        new Point(location.X - viewport.Left, location.Y - viewport.Top), hud, viewport);
}
