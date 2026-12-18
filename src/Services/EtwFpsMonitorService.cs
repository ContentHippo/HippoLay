using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace SteamMetricsOverlay.Services;

/// <summary>
/// PresentMon-style ETW FPS monitor (zero DLL injection, anti-cheat safe).
/// Consumes Microsoft-Windows-DXGI (DX10/11/12), Microsoft-Windows-D3D9 (DX9),
/// and Microsoft-Windows-DxgKrnl (Vulkan/OpenGL fallback) present events.
/// </summary>
public sealed class EtwFpsMonitorService : IDisposable
{
    private const string SessionName = "SteamMetricsOverlay-ETW-FPS";

    // Official Windows ETW Provider GUIDs (verified via wevtutil)
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9ProviderGuid = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnlProviderGuid = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    // Present Event IDs
    private const int DxgiPresentStartId = 42;
    private const int DxgiPresentMultiplaneOverlayStartId = 55;
    private const int D3D9PresentStartId = 1;
    private const int DxgKrnlPresentInfoId = 184;

    private const double RollingWindowMs = 1000.0;
    private const double StaleProcessMs = 2000.0;

    private readonly int _ownPid = Environment.ProcessId;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ConcurrentDictionary<int, ProcessFrameCounter> _counters = new();

    private TraceEventSession? _session;
    private Thread? _etwThread;
    private volatile bool _isRunning;
    private volatile bool _disposed;

    public bool IsActive => _isRunning;

    public bool IsPidPresenting(int pid)
    {
        if (!_isRunning || pid <= 4 || pid == _ownPid)
        {
            return false;
        }

        return _counters.TryGetValue(pid, out ProcessFrameCounter? counter)
            && !counter.IsStale(_clock.Elapsed.TotalMilliseconds);
    }

    public void Start()
    {
        if (_disposed || _isRunning)
        {
            return;
        }

        _etwThread = new Thread(RunEtwLoop)
        {
            Name = "EtwFpsMonitorThread",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };
        _etwThread.Start();
    }

    private void RunEtwLoop()
    {
        try
        {
            // Clean up any orphaned session from an abnormal previous exit
            using (var stale = TraceEventSession.GetActiveSession(SessionName))
            {
                stale?.Stop(noThrow: true);
            }

            _session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true
            };

            // Tight keyword masks keep ETW CPU overhead near 0%
            _session.EnableProvider(DxgiProviderGuid, TraceEventLevel.Informational, matchAnyKeywords: 0x2);
            _session.EnableProvider(D3D9ProviderGuid, TraceEventLevel.Informational, matchAnyKeywords: 0x2);
            _session.EnableProvider(DxgKrnlProviderGuid, TraceEventLevel.Informational, matchAnyKeywords: 0x1);

            // Use UnhandledEvents to avoid TDH manifest payload parsing overhead
            _session.Source.UnhandledEvents += OnRawTraceEvent;
            _isRunning = true;

            _session.Source.Process();
        }
        catch
        {
            // Swallow ETW startup/stop exceptions cleanly
        }
        finally
        {
            _isRunning = false;
        }
    }

    private void OnRawTraceEvent(TraceEvent data)
    {
        int pid = data.ProcessID;
        if (pid <= 4 || pid == _ownPid)
        {
            return;
        }

        Guid provider = data.ProviderGuid;
        int id = (int)data.ID;
        double nowMs = _clock.Elapsed.TotalMilliseconds;

        if ((provider == DxgiProviderGuid && (id == DxgiPresentStartId || id == DxgiPresentMultiplaneOverlayStartId)) ||
            (provider == D3D9ProviderGuid && id == D3D9PresentStartId))
        {
            ProcessFrameCounter counter = _counters.GetOrAdd(pid, _ => new ProcessFrameCounter());
            counter.RecordApiPresent(nowMs);
        }
        else if (provider == DxgKrnlProviderGuid && id == DxgKrnlPresentInfoId)
        {
            ProcessFrameCounter counter = _counters.GetOrAdd(pid, _ => new ProcessFrameCounter());
            counter.RecordKernelPresentFallback(nowMs);
        }
    }

    /// <summary>
    /// Returns live FPS for the foreground application (or most active presenting app if idle).
    /// </summary>
    public int? GetCurrentFps()
    {
        if (!_isRunning)
        {
            return null;
        }

        double nowMs = _clock.Elapsed.TotalMilliseconds;

        // 1. Prefer active foreground window process
        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd != IntPtr.Zero)
        {
            _ = NativeMethods.GetWindowThreadProcessId(fgHwnd, out uint fgPidUnsigned);
            int fgPid = (int)fgPidUnsigned;

            if (fgPid > 4 && fgPid != _ownPid && _counters.TryGetValue(fgPid, out ProcessFrameCounter? fgCounter))
            {
                int? fgFps = fgCounter.ComputeFps(nowMs);
                if (fgFps is > 0)
                {
                    return fgFps;
                }
            }
        }

        // 2. Fallback: find actively rendering process (e.g. borderless game when alt-tabbed) and prune stale entries
        int? bestFps = null;
        foreach (KeyValuePair<int, ProcessFrameCounter> kvp in _counters)
        {
            if (kvp.Value.IsStale(nowMs))
            {
                _counters.TryRemove(kvp.Key, out _);
                continue;
            }

            int? fps = kvp.Value.ComputeFps(nowMs);
            if (fps is > 0 && (bestFps is null || fps > bestFps))
            {
                bestFps = fps;
            }
        }

        return bestFps;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _isRunning = false;

        try
        {
            _session?.Source?.StopProcessing();
        }
        catch
        {
            // Ignore shutdown race
        }

        try
        {
            _session?.Dispose();
        }
        catch
        {
            // Ignore dispose errors
        }

        _etwThread?.Join(TimeSpan.FromMilliseconds(500));
    }

    private sealed class ProcessFrameCounter
    {
        private readonly object _lock = new();
        private readonly Queue<double> _timestampsMs = new(256);
        private double _lastApiPresentMs = double.NegativeInfinity;
        private double _lastAnyPresentMs = double.NegativeInfinity;

        public void RecordApiPresent(double nowMs)
        {
            lock (_lock)
            {
                _lastApiPresentMs = nowMs;
                _lastAnyPresentMs = nowMs;
                _timestampsMs.Enqueue(nowMs);
                TrimOld(nowMs);
            }
        }

        public void RecordKernelPresentFallback(double nowMs)
        {
            lock (_lock)
            {
                // Avoid double-counting apps already tracked via DXGI or D3D9
                if (nowMs - _lastApiPresentMs < StaleProcessMs)
                {
                    return;
                }

                _lastAnyPresentMs = nowMs;
                _timestampsMs.Enqueue(nowMs);
                TrimOld(nowMs);
            }
        }

        public int? ComputeFps(double nowMs)
        {
            lock (_lock)
            {
                TrimOld(nowMs);
                int count = _timestampsMs.Count;
                if (count < 2)
                {
                    return count == 1 && (nowMs - _lastAnyPresentMs < RollingWindowMs) ? 1 : null;
                }

                double oldest = _timestampsMs.Peek();
                double spanMs = Math.Max(nowMs - oldest, 250.0);
                // If full 1s window elapsed, count directly reflects frames/sec;
                // during ramp-up (<1s), scale proportionally by actual span.
                double fps = spanMs >= RollingWindowMs * 0.95
                    ? count
                    : (count - 1) * (1000.0 / spanMs);

                return Math.Clamp((int)Math.Round(fps), 1, 9999);
            }
        }

        public bool IsStale(double nowMs)
        {
            lock (_lock)
            {
                return nowMs - _lastAnyPresentMs > StaleProcessMs;
            }
        }

        private void TrimOld(double nowMs)
        {
            double cutoff = nowMs - RollingWindowMs;
            while (_timestampsMs.Count > 0 && _timestampsMs.Peek() < cutoff)
            {
                _timestampsMs.Dequeue();
            }
        }
    }
}
