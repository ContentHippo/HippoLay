using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SteamMetricsOverlay.Models;

namespace SteamMetricsOverlay.Services;

public static class PowerPlanHelper
{
    private const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private static string? _savedSchemeGuid;
    private static bool _switched;

    public static void ActivateHighPerformance()
    {
        if (!OperatingSystem.IsWindows() || _switched) return;
        _ = Task.Run(() =>
        {
            try
            {
                string? current = GetActiveSchemeGuid();
                if (!string.IsNullOrEmpty(current) && !current.Equals(HighPerformanceGuid, StringComparison.OrdinalIgnoreCase))
                {
                    _savedSchemeGuid = current;
                    RunPowerCfg($"/setactive {HighPerformanceGuid}");
                    _switched = true;
                }
            }
            catch
            {
                // Ignore if power plan cannot be switched on restricted systems
            }
        });
    }

    public static void RestoreOriginal()
    {
        if (!OperatingSystem.IsWindows() || !_switched || string.IsNullOrEmpty(_savedSchemeGuid)) return;
        string guid = _savedSchemeGuid;
        _switched = false;
        _savedSchemeGuid = null;
        _ = Task.Run(() =>
        {
            try { RunPowerCfg($"/setactive {guid}"); } catch { }
        });
    }

    private static string? GetActiveSchemeGuid()
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "powercfg.exe",
            Arguments = "/getactivescheme",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });
        if (proc is null) return null;
        string output = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(1500);
        Match m = Regex.Match(output, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        return m.Success ? m.Value : null;
    }

    private static void RunPowerCfg(string args)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "powercfg.exe",
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true
        });
        proc?.WaitForExit(1500);
    }
}

public sealed class BenchmarkLogger
{
    private string _activeGame = string.Empty;
    private DateTime _sessionStart;
    private readonly List<int> _fpsSamples = new(512);
    private float _peakGpuC;
    private float _peakCpuC;

    public static string BenchmarkDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "HippoLay Benchmarks");

    public void RecordSample(string gameName, SystemMetrics m)
    {
        if (!string.Equals(_activeGame, gameName, StringComparison.OrdinalIgnoreCase))
        {
            FlushSessionCsv();
            _activeGame = gameName;
            _sessionStart = DateTime.Now;
            _fpsSamples.Clear();
            _peakGpuC = 0f;
            _peakCpuC = 0f;
        }

        if (m.Fps is > 0 and int fps) _fpsSamples.Add(fps);
        if (m.GpuTempC is float gt && gt > _peakGpuC) _peakGpuC = gt;
        if (m.CpuTempC is float ct && ct > _peakCpuC) _peakCpuC = ct;
    }

    public void FlushSessionCsv()
    {
        if (string.IsNullOrEmpty(_activeGame) || _fpsSamples.Count < 5)
        {
            _activeGame = string.Empty;
            _fpsSamples.Clear();
            return;
        }

        try
        {
            Directory.CreateDirectory(BenchmarkDirectory);
            string csvPath = Path.Combine(BenchmarkDirectory, "hippolay_benchmarks.csv");
            bool writeHeader = !File.Exists(csvPath);

            int[] sorted = _fpsSamples.ToArray();
            Array.Sort(sorted);
            double avg = sorted.Average();
            int onePctLow = sorted[Math.Max(0, (int)Math.Floor(sorted.Length * 0.01))];
            int maxFps = sorted[^1];
            int durationSec = Math.Max(1, (int)(DateTime.Now - _sessionStart).TotalSeconds);

            var sb = new StringBuilder();
            if (writeHeader)
            {
                sb.AppendLine("Timestamp,Game,DurationSec,AvgFPS,OnePctLowFPS,MaxFPS,PeakGpuC,PeakCpuC");
            }
            sb.AppendLine(string.Join(",",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                $"\"{_activeGame.Replace("\"", "\"\"")}\"",
                durationSec.ToString(CultureInfo.InvariantCulture),
                Math.Round(avg).ToString(CultureInfo.InvariantCulture),
                onePctLow.ToString(CultureInfo.InvariantCulture),
                maxFps.ToString(CultureInfo.InvariantCulture),
                _peakGpuC > 0 ? Math.Round(_peakGpuC).ToString(CultureInfo.InvariantCulture) : "N/A",
                _peakCpuC > 0 ? Math.Round(_peakCpuC).ToString(CultureInfo.InvariantCulture) : "N/A"));

            File.AppendAllText(csvPath, sb.ToString());
        }
        catch
        {
            // Ignore file lock errors
        }
        finally
        {
            _activeGame = string.Empty;
            _fpsSamples.Clear();
        }
    }
}

public sealed class DiscordRpcHelper : IDisposable
{
    private const string ClientId = "1318534824872345600";
    private NamedPipeClientStream? _pipe;
    private bool _handshaken;
    private long _lastUpdateMs = -20000;

    public void UpdateIfDue(string? activeGame, SystemMetrics m)
    {
        if (!OperatingSystem.IsWindows()) return;
        long now = Environment.TickCount64;
        if (now - _lastUpdateMs < 15000) return;
        _lastUpdateMs = now;

        string details = string.IsNullOrWhiteSpace(activeGame)
            ? "Monitoring System"
            : $"Playing {Path.GetFileNameWithoutExtension(activeGame)}";

        var stateParts = new List<string>(3);
        if (m.Fps is > 0) stateParts.Add($"{m.Fps} FPS");
        if (m.GpuTempC.HasValue) stateParts.Add($"GPU {Math.Round(m.GpuTempC.Value):0}\u00B0C");
        if (m.CpuTempC.HasValue) stateParts.Add($"CPU {Math.Round(m.CpuTempC.Value):0}\u00B0C");
        string state = stateParts.Count > 0 ? string.Join(" \u00B7 ", stateParts) : "HippoLay Overlay";

        _ = Task.Run(() => SendPresence(details, state));
    }

    public void Clear()
    {
        try
        {
            _pipe?.Dispose();
            _pipe = null;
            _handshaken = false;
        }
        catch { }
    }

    private void SendPresence(string details, string state)
    {
        try
        {
            if (_pipe is null || !_pipe.IsConnected)
            {
                _pipe?.Dispose();
                _pipe = new NamedPipeClientStream(".", "discord-ipc-0", PipeDirection.InOut, PipeOptions.Asynchronous);
                _pipe.Connect(250);
                _handshaken = false;
            }

            if (!_handshaken)
            {
                string hs = JsonSerializer.Serialize(new { v = 1, client_id = ClientId });
                WriteFrame(0, hs);
                ReadFrameNonBlocking();
                _handshaken = true;
            }

            string payload = JsonSerializer.Serialize(new
            {
                cmd = "SET_ACTIVITY",
                args = new
                {
                    pid = Environment.ProcessId,
                    activity = new { details, state }
                },
                nonce = Guid.NewGuid().ToString("N")
            });
            WriteFrame(1, payload);
            ReadFrameNonBlocking();
        }
        catch
        {
            Clear();
        }
    }

    private void WriteFrame(int opcode, string json)
    {
        if (_pipe is null) return;
        byte[] body = Encoding.UTF8.GetBytes(json);
        byte[] frame = new byte[8 + body.Length];
        BitConverter.GetBytes(opcode).CopyTo(frame, 0);
        BitConverter.GetBytes(body.Length).CopyTo(frame, 4);
        Buffer.BlockCopy(body, 0, frame, 8, body.Length);
        _pipe.Write(frame, 0, frame.Length);
        _pipe.Flush();
    }

    private void ReadFrameNonBlocking()
    {
        if (_pipe is null || !_pipe.IsConnected) return;
        byte[] hdr = new byte[8];
        if (_pipe.Read(hdr, 0, 8) == 8)
        {
            int len = BitConverter.ToInt32(hdr, 4);
            if (len > 0 && len < 65536)
            {
                byte[] dump = new byte[len];
                _ = _pipe.Read(dump, 0, len);
            }
        }
    }

    public void Dispose() => Clear();
}
