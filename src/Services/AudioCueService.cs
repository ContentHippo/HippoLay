using System.Drawing;
using System.Drawing.Imaging;
using System.Media;

namespace HippoLay.Services;

/// <summary>
/// Ultra-lightweight in-memory WAV sound cues (zero disk audio assets).
/// </summary>
public static class AudioCueService
{
    private static readonly Lazy<byte[]> ClickWav = new(() => BuildToneWav([(780.0, 14, 0.08)]));
    private static readonly Lazy<byte[]> GameHookWav = new(() => BuildToneWav([(523.25, 45, 0.11), (659.25, 65, 0.13)]));
    private static readonly Lazy<byte[]> ShutterWav = new(() => BuildToneWav([(1180.0, 18, 0.11), (860.0, 26, 0.09)]));
    private static readonly Lazy<byte[]> AlertWav = new(() => BuildToneWav([(880.0, 55, 0.14), (0.0, 35, 0.0), (880.0, 65, 0.14)]));
    private static readonly Lazy<byte[]> MicMuteWav = new(() => BuildToneWav([(540.0, 40, 0.12), (380.0, 55, 0.13)]));
    private static readonly Lazy<byte[]> MicUnmuteWav = new(() => BuildToneWav([(480.0, 35, 0.11), (720.0, 50, 0.13)]));
    private static readonly object Gate = new();
    private static readonly Queue<byte[]> Pending = new();
    private static bool _enabled = true;
    private static bool _playing;
    private static SoundPlayer? _active;

    public static void SetEnabled(bool enabled)
    {
        lock (Gate)
        {
            _enabled = enabled;
            if (!enabled)
            {
                Pending.Clear();
                try { _active?.Stop(); } catch { }
            }
        }
    }

    public static void PlayClick(bool enabled) { if (enabled) PlayAsync(ClickWav.Value); }
    public static void PlayGameHooked(bool enabled) { if (enabled) PlayAsync(GameHookWav.Value); }
    public static void PlayScreenshot(bool enabled) { if (enabled) PlayAsync(ShutterWav.Value); }
    public static void PlayThermalAlert(bool enabled) { if (enabled) PlayAsync(AlertWav.Value); }
    public static void PlayMicToggle(bool enabled, bool nowMuted) { if (enabled) PlayAsync(nowMuted ? MicMuteWav.Value : MicUnmuteWav.Value); }

    private static void PlayAsync(byte[] wav)
    {
        lock (Gate)
        {
            if (!_enabled || Pending.Count >= 8) return;
            Pending.Enqueue(wav);
            if (_playing) return;
            _playing = true;
        }
        _ = Task.Run(() =>
        {
            while (true)
            {
                byte[] next;
                lock (Gate)
                {
                    if (!_enabled || Pending.Count == 0) { _playing = false; return; }
                    next = Pending.Dequeue();
                }
                try
                {
                    using var ms = new MemoryStream(next, writable: false);
                    using var sp = new SoundPlayer(ms);
                    lock (Gate) { if (!_enabled) continue; _active = sp; }
                    try { sp.PlaySync(); }
                    finally { lock (Gate) { _active = null; } }
                }
                catch { /* Audio output may be unavailable. */ }
            }
        });
    }

    private static byte[] BuildToneWav((double FreqHz, int DurationMs, double Amplitude)[] segments)
    {
        const int sampleRate = 22050;
        const short channels = 1;
        const short bitsPerSample = 16;

        int totalSamples = segments.Sum(s => (int)(sampleRate * (s.DurationMs / 1000.0)));
        int dataBytes = totalSamples * (bitsPerSample / 8);

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        foreach ((double freq, int durMs, double amp) in segments)
        {
            int count = (int)(sampleRate * (durMs / 1000.0));
            for (int i = 0; i < count; i++)
            {
                if (freq <= 1.0 || amp <= 0.0)
                {
                    bw.Write((short)0);
                    continue;
                }

                // Soft attack/decay envelope prevents pops/clicks
                double t = i / (double)count;
                double env = Math.Min(1.0, Math.Min(t / 0.12, (1.0 - t) / 0.25));
                double sample = Math.Sin(2.0 * Math.PI * freq * (i / (double)sampleRate)) * amp * env;
                bw.Write((short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue));
            }
        }

        bw.Flush();
        return ms.ToArray();
    }
}

public static class SystemQolService
{
    public static int CleanStandbyMemory()
    {
        long beforeAvail = GetAvailPhysBytes();
        int ownPid = Environment.ProcessId;

        foreach (System.Diagnostics.Process proc in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4 || proc.Id == ownPid) continue;
                IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_INFORMATION | NativeMethods.PROCESS_SET_QUOTA, false, proc.Id);
                if (hProc != IntPtr.Zero)
                {
                    try { NativeMethods.EmptyWorkingSet(hProc); }
                    finally { NativeMethods.CloseHandle(hProc); }
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }

        long afterAvail = GetAvailPhysBytes();
        long deltaMb = Math.Max(0, (afterAvail - beforeAvail) / (1024L * 1024L));
        return (int)deltaMb;
    }

    public static string? CaptureScreenshot(Screen? screen)
    {
        try
        {
            Screen target = screen ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];
            Rectangle bounds = target.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;

            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "HippoLay Captures");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"HippoLay_{DateTime.Now:yyyyMMdd_HHmmss}.png");

            using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
            }
            bmp.Save(file, ImageFormat.Png);
            return file;
        }
        catch (Exception ex)
        {
            AppLogger.Error("SystemQolService.CaptureScreenshot", ex);
            return null;
        }
    }

    private static long GetAvailPhysBytes()
    {
        var st = new NativeMethods.MemoryStatusEx
        {
            dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MemoryStatusEx>()
        };
        return NativeMethods.GlobalMemoryStatusEx(ref st) ? (long)st.ullAvailPhys : 0L;
    }
}
