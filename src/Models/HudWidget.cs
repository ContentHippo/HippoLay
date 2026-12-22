using System.Drawing;

namespace HippoLay.Models;

public sealed class HudWidget
{
    public string Id { get; set; } = "";
    public float X { get; set; } = 0.02f;
    public float Y { get; set; } = 0.02f;
    public float Scale { get; set; } = 1f;
    public int? ColorArgb { get; set; }
    public bool Visible { get; set; } = true;

    public static readonly string[] MetricIds = ["FPS", "GPU", "CPU", "VRAM", "PWR", "RAM", "PING", "NET", "TIME", "TMR", "MIC", "GRAPH"];
    public static List<HudWidget> Defaults() => MetricIds.Select((id, i) => new HudWidget
    {
        Id = id, X = .02f, Y = Math.Min(.9f, .02f + i * .065f)
    }).ToList();

    public static bool IsEnabled(string id, OverlaySettings s) => id switch
    {
        "FPS" => s.ShowFps, "GPU" => s.ShowGpu, "CPU" => s.ShowCpu,
        "VRAM" => s.ShowVramInOverlay, "PWR" => s.ShowPowerInOverlay,
        "RAM" => s.ShowRam, "PING" => s.ShowPing, "NET" => s.ShowNetworkInOverlay,
        "TIME" => s.ShowClockInOverlay, "TMR" => s.ShowStopwatchInOverlay,
        "MIC" => s.ShowMicMuteInOverlay, "GRAPH" => s.ShowOverlayFrameGraph, _ => false
    };

    public static void ApplyVisibility(HudWidget w, OverlaySettings s)
    {
        switch (w.Id)
        {
            case "FPS": s.ShowFps = w.Visible; break;
            case "GPU": s.ShowGpu = w.Visible; break;
            case "CPU": s.ShowCpu = w.Visible; break;
            case "VRAM": s.ShowVramInOverlay = w.Visible; break;
            case "PWR": s.ShowPowerInOverlay = w.Visible; break;
            case "RAM": s.ShowRam = w.Visible; break;
            case "PING": s.ShowPing = w.Visible; break;
            case "NET": s.ShowNetworkInOverlay = w.Visible; break;
            case "TIME": s.ShowClockInOverlay = w.Visible; break;
            case "TMR": s.ShowStopwatchInOverlay = w.Visible; break;
            case "MIC": s.ShowMicMuteInOverlay = w.Visible; break;
            case "GRAPH": s.ShowOverlayFrameGraph = w.Visible; break;
        }
    }

    public static Point Position(HudWidget widget, Size canvas, Size size) => new(
        Math.Clamp((int)(Math.Clamp(float.IsFinite(widget.X) ? widget.X : 0, 0, 1) * canvas.Width), 0, Math.Max(0, canvas.Width - size.Width)),
        Math.Clamp((int)(Math.Clamp(float.IsFinite(widget.Y) ? widget.Y : 0, 0, 1) * canvas.Height), 0, Math.Max(0, canvas.Height - size.Height)));
}
