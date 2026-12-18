#if LINUX
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace HippoLay.Linux;

internal static class LinuxApp
{
    [DllImport("libc")]
    private static extern uint geteuid();

    private static long _prevTotalCpu;
    private static long _prevIdleCpu;
    private static long _prevRxBytes;
    private static long _prevTxBytes;
    private static double _prevNetMs;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private static async Task<int> Main(string[] args)
    {
        if (geteuid() != 0 && !args.Contains("--no-elevate", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine("[HippoLay] Running without root. Some MSR/fan sensors may require elevated permissions.");
            Console.Write("Grant elevated permissions via pkexec? [y/N]: ");
            string? ans = Console.ReadLine();
            if (ans?.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) == true)
            {
                try
                {
                    string exe = Environment.ProcessPath ?? "SteamMetricsOverlay";
                    var p = Process.Start(new ProcessStartInfo("pkexec", $"\"{exe}\" --no-elevate") { UseShellExecute = false });
                    if (p is not null)
                    {
                        await p.WaitForExitAsync();
                        return p.ExitCode;
                    }
                }
                catch
                {
                    Console.WriteLine("[HippoLay] pkexec unavailable; continuing in standard user mode.");
                }
            }
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        // Start lightweight local web dashboard on http://localhost:47890 for 2nd-screen browser view
        _ = Task.Run(() => RunWebTelemetryServerAsync(cts.Token), cts.Token);

        Console.WriteLine("HippoLay Linux Telemetry running (Dashboard: http://localhost:47890) — Press Ctrl+C to exit.");

        while (!cts.IsCancellationRequested)
        {
            LinuxSnapshot snap = PollAll();
            Console.Write($"\rCPU: {Fmt(snap.CpuTempC, "°C")} {Fmt(snap.CpuUsagePct, "%")} | " +
                          $"GPU: {Fmt(snap.GpuTempC, "°C")} {Fmt(snap.GpuUsagePct, "%")} | " +
                          $"RAM: {Fmt(snap.RamUsedGb, "GB")}/{Fmt(snap.RamTotalGb, "GB")} | " +
                          $"PING: {(snap.PingMs.HasValue ? $"{snap.PingMs}ms" : "--ms")}   ");
            try
            {
                await Task.Delay(1000, cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        Console.WriteLine();
        return 0;
    }

    private static string Fmt(float? v, string unit) =>
        v.HasValue ? $"{Math.Round(v.Value, 1).ToString(CultureInfo.InvariantCulture)}{unit}" : $"--{unit}";

    private static LinuxSnapshot PollAll()
    {
        float? cpuUsage = ReadProcStatCpuUsage();
        float? cpuTemp = ReadLinuxCpuTemp();
        ReadLinuxGpu(out float? gpuTemp, out float? gpuUsage);
        ReadProcMemInfo(out float? ramUsed, out float? ramTotal, out float? ramPct);
        ReadLinuxNetwork(out int? pingMs, out float? downMbps, out float? upMbps);
        string spotify = ReadSpotifyTrack();

        return new LinuxSnapshot(cpuTemp, cpuUsage, gpuTemp, gpuUsage, ramUsed, ramTotal, ramPct, pingMs, downMbps, upMbps, spotify);
    }

    private static float? ReadProcStatCpuUsage()
    {
        try
        {
            string? line = File.ReadLines("/proc/stat").FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
            if (line is null) return null;

            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5) return null;

            long user = long.Parse(parts[1], CultureInfo.InvariantCulture);
            long nice = long.Parse(parts[2], CultureInfo.InvariantCulture);
            long sys = long.Parse(parts[3], CultureInfo.InvariantCulture);
            long idle = long.Parse(parts[4], CultureInfo.InvariantCulture);
            long iowait = parts.Length > 5 ? long.Parse(parts[5], CultureInfo.InvariantCulture) : 0;

            long total = user + nice + sys + idle + iowait;
            long idleAll = idle + iowait;

            long dTotal = total - _prevTotalCpu;
            long dIdle = idleAll - _prevIdleCpu;
            _prevTotalCpu = total;
            _prevIdleCpu = idleAll;

            if (dTotal <= 0) return null;
            return (float)Math.Clamp((dTotal - dIdle) * 100.0 / dTotal, 0.0, 100.0);
        }
        catch
        {
            return null;
        }
    }

    private static float? ReadLinuxCpuTemp()
    {
        try
        {
            if (Directory.Exists("/sys/class/hwmon"))
            {
                string[] preferred = ["k10temp", "zenpower", "coretemp", "acpitz"];
                foreach (string target in preferred)
                {
                    foreach (string hwmon in Directory.GetDirectories("/sys/class/hwmon"))
                    {
                        string nameFile = Path.Combine(hwmon, "name");
                        if (!File.Exists(nameFile)) continue;
                        string name = File.ReadAllText(nameFile).Trim();
                        if (!name.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;

                        string tempFile = Path.Combine(hwmon, "temp1_input");
                        if (File.Exists(tempFile) &&
                            long.TryParse(File.ReadAllText(tempFile).Trim(), out long milliC))
                        {
                            return milliC / 1000f;
                        }
                    }
                }
            }

            if (Directory.Exists("/sys/class/thermal"))
            {
                foreach (string tz in Directory.GetDirectories("/sys/class/thermal", "thermal_zone*"))
                {
                    string tempFile = Path.Combine(tz, "temp");
                    if (File.Exists(tempFile) &&
                        long.TryParse(File.ReadAllText(tempFile).Trim(), out long milliC) &&
                        milliC > 5000)
                    {
                        return milliC / 1000f;
                    }
                }
            }
        }
        catch
        {
            // Ignore sysfs read errors
        }
        return null;
    }

    private static void ReadLinuxGpu(out float? tempC, out float? loadPct)
    {
        tempC = null;
        loadPct = null;

        // 1. NVIDIA via nvidia-smi
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=temperature.gpu,utilization.gpu --format=csv,noheader,nounits",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            });
            if (proc is not null)
            {
                string outStr = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(600);
                string? line = outStr.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(line))
                {
                    string[] p = line.Split(',');
                    if (p.Length >= 2)
                    {
                        if (float.TryParse(p[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float t)) tempC = t;
                        if (float.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float l)) loadPct = l;
                        if (tempC.HasValue || loadPct.HasValue) return;
                    }
                }
            }
        }
        catch
        {
            // nvidia-smi not installed
        }

        // 2. AMD (amdgpu) / Intel (i915 / xe) via /sys/class/drm
        try
        {
            if (Directory.Exists("/sys/class/drm"))
            {
                foreach (string card in Directory.GetDirectories("/sys/class/drm", "card*"))
                {
                    string dev = Path.Combine(card, "device");
                    string busy = Path.Combine(dev, "gpu_busy_percent");
                    if (File.Exists(busy) && float.TryParse(File.ReadAllText(busy).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
                    {
                        loadPct = b;
                    }

                    string hwmonRoot = Path.Combine(dev, "hwmon");
                    if (Directory.Exists(hwmonRoot))
                    {
                        foreach (string hw in Directory.GetDirectories(hwmonRoot))
                        {
                            string tFile = Path.Combine(hw, "temp1_input");
                            if (File.Exists(tFile) && long.TryParse(File.ReadAllText(tFile).Trim(), out long mc))
                            {
                                tempC = mc / 1000f;
                                break;
                            }
                        }
                    }

                    if (tempC.HasValue || loadPct.HasValue) return;
                }
            }
        }
        catch
        {
            // Ignore DRM sysfs errors
        }
    }

    private static void ReadProcMemInfo(out float? usedGb, out float? totalGb, out float? pct)
    {
        usedGb = null;
        totalGb = null;
        pct = null;

        try
        {
            long totalKb = 0;
            long availKb = 0;
            foreach (string line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                    totalKb = ParseMemKb(line);
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    availKb = ParseMemKb(line);
            }

            if (totalKb > 0)
            {
                double total = totalKb / (1024.0 * 1024.0);
                double used = (totalKb - availKb) / (1024.0 * 1024.0);
                totalGb = (float)total;
                usedGb = (float)used;
                pct = (float)(used / total * 100.0);
            }
        }
        catch
        {
            // Ignore /proc/meminfo errors
        }
    }

    private static long ParseMemKb(string line)
    {
        string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out long kb) ? kb : 0;
    }

    private static void ReadLinuxNetwork(out int? pingMs, out float? downMbps, out float? upMbps)
    {
        pingMs = null;
        downMbps = null;
        upMbps = null;

        try
        {
            long rx = 0;
            long tx = 0;
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                IPv4InterfaceStatistics s = ni.GetIPv4Statistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }

            double now = Clock.Elapsed.TotalMilliseconds;
            if (_prevNetMs > 0)
            {
                double dt = Math.Max(0.2, (now - _prevNetMs) / 1000.0);
                downMbps = (float)((rx - _prevRxBytes) * 8.0 / 1_000_000.0 / dt);
                upMbps = (float)((tx - _prevTxBytes) * 8.0 / 1_000_000.0 / dt);
            }
            _prevRxBytes = rx;
            _prevTxBytes = tx;
            _prevNetMs = now;

            using var ping = new Ping();
            PingReply reply = ping.Send("1.1.1.1", 500);
            if (reply.Status == IPStatus.Success) pingMs = (int)reply.RoundtripTime;
        }
        catch
        {
            // Ignore network errors
        }
    }

    private static string ReadSpotifyTrack()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("playerctl", "-p spotify metadata --format \"{{artist}} - {{title}}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            });
            if (p is null) return "Spotify";
            string s = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(300);
            return string.IsNullOrWhiteSpace(s) ? "Spotify Idle" : s;
        }
        catch
        {
            return "Spotify (playerctl)";
        }
    }

    private static async Task RunWebTelemetryServerAsync(CancellationToken ct)
    {
        try
        {
            using var listener = new HttpListener();
            listener.Prefixes.Add("http://localhost:47890/");
            listener.Start();

            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext ctx = await listener.GetContextAsync().WaitAsync(ct);
                string path = ctx.Request.Url?.AbsolutePath ?? "/";

                if (path == "/api/metrics")
                {
                    string json = JsonSerializer.Serialize(PollAll());
                    byte[] bytes = Encoding.UTF8.GetBytes(json);
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.OutputStream.WriteAsync(bytes, ct);
                }
                else
                {
                    const string html = """
                    <!DOCTYPE html><html><head><meta charset="utf-8"><title>HippoLay Linux</title>
                    <style>body{background:#0b0e14;color:#eef4fa;font-family:system-ui,sans-serif;margin:24px}
                    .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:14px}
                    .card{background:#121721;border:1px solid #202736;border-radius:12px;padding:18px}
                    .lbl{font-size:12px;color:#8c9ab0;font-weight:700}.val{font-size:32px;font-weight:700;margin-top:6px}
                    </style></head><body><h2>HippoLay — Linux Telemetry</h2><div class="grid" id="g"></div>
                    <script>setInterval(async()=>{const d=await(await fetch('/api/metrics')).json();
                    document.getElementById('g').innerHTML=`
                    <div class="card"><div class="lbl">CPU</div><div class="val">${d.CpuTempC??'--'}°C · ${d.CpuUsagePct?.toFixed(0)??'--'}%</div></div>
                    <div class="card"><div class="lbl">GPU</div><div class="val">${d.GpuTempC??'--'}°C · ${d.GpuUsagePct?.toFixed(0)??'--'}%</div></div>
                    <div class="card"><div class="lbl">RAM</div><div class="val">${d.RamUsedGb?.toFixed(1)??'--'} / ${d.RamTotalGb?.toFixed(0)??'--'} GB</div></div>
                    <div class="card"><div class="lbl">PING</div><div class="val">${d.PingMs??'--'} ms</div></div>
                    <div class="card"><div class="lbl">SPOTIFY</div><div class="val" style="font-size:18px">${d.Spotify}</div></div>`;},1000);
                    </script></body></html>
                    """;
                    byte[] bytes = Encoding.UTF8.GetBytes(html);
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    await ctx.Response.OutputStream.WriteAsync(bytes, ct);
                }
                ctx.Response.Close();
            }
        }
        catch
        {
            // Ignore shutdown / port-in-use errors
        }
    }

    private sealed record LinuxSnapshot(
        float? CpuTempC,
        float? CpuUsagePct,
        float? GpuTempC,
        float? GpuUsagePct,
        float? RamUsedGb,
        float? RamTotalGb,
        float? RamUsagePct,
        int? PingMs,
        float? NetDownMbps,
        float? NetUpMbps,
        string Spotify
    );
}
#endif
