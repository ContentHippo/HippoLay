using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace HippoLay.Services;

public readonly record struct FpsSample(int? Fps, int? OnePctLowFps, int? PointOnePctLowFps, double? FrameTimeMs);

/// <summary>
/// PresentMon-grade ETW FPS monitor (zero DLL injection, anti-cheat safe).
/// Uses hardware kernel QPC timestamps (TimeStampRelativeMSec), DXGI/D3D9 PresentStart->PresentStop
/// pairing (filtering DXGI_PRESENT_TEST, WAS_STILL_DRAWING, and OCCLUDED), per-SwapChain stream
/// isolation, and filtered DxgKrnl Present_V1 fallback for Vulkan/OpenGL.
/// </summary>
public sealed class EtwFpsMonitorService : IDisposable
{
    private const string SessionName = "HippoLay-ETW-FPS";

    // Official Windows ETW Provider GUIDs
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9ProviderGuid = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnlProviderGuid = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    // DXGI Event IDs
    private const int DxgiPresentStartId = 42;
    private const int DxgiPresentStopId = 43;
    private const int DxgiPresentMpoStartId = 55;
    private const int DxgiPresentMpoStopId = 56;

    // D3D9 Event IDs
    private const int D3D9PresentStartId = 1;
    private const int D3D9PresentStopId = 2;

    // DxgKrnl Event IDs & Keyword
    private const int DxgKrnlPresentInfoId = 184;
    private const ulong DxgKrnlPresentKeyword = 0x08000000UL;

    // DXGI & D3D9 Flags / Status codes
    private const uint DxgiPresentTestFlag = 0x00000001u;
    private const uint DxgiStatusOccluded = 0x087A0001u;
    private const uint DxgiStatusPresentRequired = 0x087A002Fu;
    private const uint D3D9StatusOccluded = 0x08760878u;

    // D3DKMT_PRESENTFLAGS (from Windows dxgkrnl.sys TDH manifest)
    // Valid real display presents: Blt(0x1) | Flip(0x4) | RedirectedFlip(0x8000) | RedirectedBlt(0x10000) | FlipStereo(0x20000)
    private const uint DxgkValidPresentMask = 0x00038005u;
    // Ignore non-display tokens: FlipDoNotFlip(0x8) | PresentToBitmap(0x4000) | PresentHistoryTokenOnly(0x200000) | CrossAdapter(0x4000000)
    private const uint DxgkIgnorePresentMask = 0x04204008u;

    private const double RollingWindowMs = 1000.0;
    private const double StaleWallMs = 2200.0;

    private readonly int _ownPid = Environment.ProcessId;
    private readonly Stopwatch _wallClock = Stopwatch.StartNew();
    private readonly ConcurrentDictionary<int, ProcessFrameCounter> _counters = new();
    private readonly ConcurrentDictionary<int, PendingApiPresent> _pendingDxgi = new();
    private readonly ConcurrentDictionary<int, PendingApiPresent> _pendingD3D9 = new();

    private TraceEventSession? _session;
    private Thread? _etwThread;
    private volatile bool _isRunning;
    private volatile bool _disposed;
    private long _lastCleanupTick;

    public bool IsActive => _isRunning;

    public bool IsPidPresenting(int pid)
    {
        if (!_isRunning || pid <= 4 || pid == _ownPid)
        {
            return false;
        }

        return _counters.TryGetValue(pid, out ProcessFrameCounter? counter)
            && !counter.IsStale(_wallClock.Elapsed.TotalMilliseconds);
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
            Priority = ThreadPriority.AboveNormal
        };
        _etwThread.Start();
    }

    private void RunEtwLoop()
    {
        try
        {
            using (var stale = TraceEventSession.GetActiveSession(SessionName))
            {
                stale?.Stop(noThrow: true);
            }

            _session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true,
                BufferSizeMB = 16,
                BufferQuantumKB = 16
            };

            // Tight kernel keyword filters: DXGI Events (0x2), D3D9 Events (0x2), DxgKrnl Present-only (0x08000000)
            _session.EnableProvider(DxgiProviderGuid, TraceEventLevel.Informational, matchAnyKeywords: 0x2);
            _session.EnableProvider(D3D9ProviderGuid, TraceEventLevel.Informational, matchAnyKeywords: 0x2);
            _session.EnableProvider(DxgKrnlProviderGuid, TraceEventLevel.Informational, matchAnyKeywords: DxgKrnlPresentKeyword);

            _session.Source.UnhandledEvents += OnRawTraceEvent;
            _isRunning = true;
            AppLogger.Info("ETW FPS session started.");

            _session.Source.Process();
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                AppLogger.Error("ETW FPS session failed to start", ex);
            }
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
        double qpcMs = data.TimeStampRelativeMSec;
        double wallMs = _wallClock.Elapsed.TotalMilliseconds;

        if (provider == DxgiProviderGuid)
        {
            if (id is DxgiPresentStartId or DxgiPresentMpoStartId)
            {
                int ptrSz = data.PointerSize;
                if (data.EventDataLength < ptrSz + 4) return;
                IntPtr ptr = data.DataStart;
                ulong swapChain = ReadPointer(ptr, 0, ptrSz);
                uint flags = (uint)Marshal.ReadInt32(ptr, ptrSz);

                // Ignore dummy occlusion test presents
                if ((flags & DxgiPresentTestFlag) != 0)
                {
                    _pendingDxgi.TryRemove(data.ThreadID, out _);
                    return;
                }

                if (_pendingDxgi.Count > 256) _pendingDxgi.Clear();
                _pendingDxgi[data.ThreadID] = new PendingApiPresent(pid, swapChain, qpcMs);
            }
            else if (id is DxgiPresentStopId or DxgiPresentMpoStopId)
            {
                if (!_pendingDxgi.TryRemove(data.ThreadID, out PendingApiPresent pending) || pending.Pid != pid)
                {
                    return;
                }

                if (data.EventDataLength >= 4)
                {
                    uint hr = (uint)Marshal.ReadInt32(data.DataStart, 0);
                    if ((hr & 0x80000000u) != 0 || hr == DxgiStatusOccluded || hr == DxgiStatusPresentRequired)
                    {
                        return;
                    }
                }

                ProcessFrameCounter counter = _counters.GetOrAdd(pid, _ => new ProcessFrameCounter());
                counter.RecordApiPresent(pending.StreamKey, qpcMs, wallMs);
            }
        }
        else if (provider == D3D9ProviderGuid)
        {
            if (id == D3D9PresentStartId)
            {
                int ptrSz = data.PointerSize;
                ulong swapChain = data.EventDataLength >= ptrSz ? ReadPointer(data.DataStart, 0, ptrSz) : 1UL;
                if (_pendingD3D9.Count > 128) _pendingD3D9.Clear();
                _pendingD3D9[data.ThreadID] = new PendingApiPresent(pid, swapChain, qpcMs);
            }
            else if (id == D3D9PresentStopId)
            {
                if (!_pendingD3D9.TryRemove(data.ThreadID, out PendingApiPresent pending) || pending.Pid != pid)
                {
                    return;
                }

                if (data.EventDataLength >= 4)
                {
                    uint hr = (uint)Marshal.ReadInt32(data.DataStart, 0);
                    if ((hr & 0x80000000u) != 0 || hr == D3D9StatusOccluded)
                    {
                        return;
                    }
                }

                ProcessFrameCounter counter = _counters.GetOrAdd(pid, _ => new ProcessFrameCounter());
                counter.RecordApiPresent(pending.StreamKey, qpcMs, wallMs);
            }
        }
        else if (provider == DxgKrnlProviderGuid && id == DxgKrnlPresentInfoId)
        {
            // PresentArgs_V1: uint32 hContext (0), ptr hWindow (4), uint32 VidPn (4+p), uint32 FlipInt (8+p), uint32 Flags (12+p), uint32 ReturnStatus (16+p)
            int ptrSz = data.PointerSize;
            ulong streamKey = 1UL;
            if (data.EventDataLength >= 20 + ptrSz)
            {
                IntPtr ptr = data.DataStart;
                uint hContext = (uint)Marshal.ReadInt32(ptr, 0);
                ulong hWindow = ReadPointer(ptr, 4, ptrSz);
                uint vidPn = (uint)Marshal.ReadInt32(ptr, 4 + ptrSz);
                uint flags = (uint)Marshal.ReadInt32(ptr, 12 + ptrSz);
                uint status = (uint)Marshal.ReadInt32(ptr, 16 + ptrSz);

                if (status != 0 || (flags & DxgkIgnorePresentMask) != 0 || (flags & DxgkValidPresentMask) == 0)
                {
                    return;
                }

                streamKey = hContext != 0 ? (((ulong)vidPn << 32) | hContext) : (hWindow != 0 ? hWindow : 1UL);
            }

            ProcessFrameCounter counter = _counters.GetOrAdd(pid, _ => new ProcessFrameCounter());
            counter.RecordKernelPresentFallback(streamKey, qpcMs, wallMs);
        }
    }

    private static ulong ReadPointer(IntPtr basePtr, int offset, int pointerSize) =>
        pointerSize == 8
            ? (ulong)Marshal.ReadInt64(basePtr, offset)
            : (uint)Marshal.ReadInt32(basePtr, offset);

    /// <summary>
    /// Computes accurate FPS, 1% Low FPS, and FrameTime (ms) strictly for the specified target process ID.
    /// </summary>
    public FpsSample GetFpsForPid(int targetPid)
    {
        if (!_isRunning)
        {
            return default;
        }

        double nowWallMs = _wallClock.Elapsed.TotalMilliseconds;
        PruneStaleCountersIfDue(nowWallMs);

        if (targetPid <= 4 || targetPid == _ownPid || !_counters.TryGetValue(targetPid, out ProcessFrameCounter? counter))
        {
            return default;
        }

        return counter.ComputeSample(nowWallMs);
    }

    /// <summary>
    /// Copies the most recent individual frame-time intervals (ms) in chronological order without heap allocations.
    /// </summary>
    public int CopyRecentFrameTimes(int targetPid, Span<float> destination)
    {
        if (!_isRunning || destination.IsEmpty || targetPid <= 4 || targetPid == _ownPid)
        {
            return 0;
        }

        if (!_counters.TryGetValue(targetPid, out ProcessFrameCounter? counter))
        {
            return 0;
        }

        return counter.CopyRecentFrameTimes(_wallClock.Elapsed.TotalMilliseconds, destination);
    }

    private void PruneStaleCountersIfDue(double nowWallMs)
    {
        long nowTick = Environment.TickCount64;
        if (nowTick - Interlocked.Read(ref _lastCleanupTick) < 5000)
        {
            return;
        }

        Interlocked.Exchange(ref _lastCleanupTick, nowTick);
        foreach (KeyValuePair<int, ProcessFrameCounter> kvp in _counters)
        {
            if (kvp.Value.IsStale(nowWallMs))
            {
                _counters.TryRemove(kvp.Key, out _);
            }
        }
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
        catch { }

        try
        {
            _session?.Dispose();
        }
        catch { }

        _etwThread?.Join(TimeSpan.FromMilliseconds(500));
    }

    private readonly record struct PendingApiPresent(int Pid, ulong StreamKey, double StartQpcMs);

    /// <summary>
    /// Per-process frame tracker supporting per-SwapChain isolation so multi-window / overlay
    /// swapchains inside a game process never sum together. Exposed internally for deterministic unit tests.
    /// </summary>
    internal sealed class ProcessFrameCounter
    {
        private const int MaxStreams = 4;
        private readonly object _lock = new();
        private readonly List<SwapChainStream> _apiStreams = new(MaxStreams);
        private readonly List<SwapChainStream> _kernelStreams = new(MaxStreams);
        private double _lastApiWallMs = double.NegativeInfinity;
        private double _lastAnyWallMs = double.NegativeInfinity;

        public void RecordApiPresent(ulong streamKey, double qpcMs, double wallMs)
        {
            lock (_lock)
            {
                _lastApiWallMs = wallMs;
                _lastAnyWallMs = wallMs;
                GetOrCreateStream(_apiStreams, streamKey, wallMs).Record(qpcMs, wallMs);
            }
        }

        public void RecordKernelPresentFallback(ulong streamKey, double qpcMs, double wallMs)
        {
            lock (_lock)
            {
                // Suppress kernel DxgKrnl events when user-mode DXGI/D3D9 API events are active for this PID
                if (wallMs - _lastApiWallMs < StaleWallMs)
                {
                    return;
                }

                _lastAnyWallMs = wallMs;
                GetOrCreateStream(_kernelStreams, streamKey, wallMs).Record(qpcMs, wallMs);
            }
        }

        public FpsSample ComputeSample(double nowWallMs)
        {
            lock (_lock)
            {
                if (nowWallMs - _lastAnyWallMs > StaleWallMs)
                {
                    return default;
                }

                List<SwapChainStream> activeList = (nowWallMs - _lastApiWallMs <= StaleWallMs) ? _apiStreams : _kernelStreams;
                SwapChainStream? primary = null;
                int bestCount = 0;

                for (int i = 0; i < activeList.Count; i++)
                {
                    SwapChainStream s = activeList[i];
                    if (s.IsStale(nowWallMs)) continue;
                    int cnt = s.RecentFrameCount;
                    if (cnt > bestCount)
                    {
                        bestCount = cnt;
                        primary = s;
                    }
                }

                return primary is not null ? primary.ComputeSample(nowWallMs) : default;
            }
        }

        public int CopyRecentFrameTimes(double nowWallMs, Span<float> destination)
        {
            lock (_lock)
            {
                if (nowWallMs - _lastAnyWallMs > StaleWallMs)
                {
                    return 0;
                }

                List<SwapChainStream> activeList = (nowWallMs - _lastApiWallMs <= StaleWallMs) ? _apiStreams : _kernelStreams;
                SwapChainStream? primary = null;
                int bestCount = 0;

                for (int i = 0; i < activeList.Count; i++)
                {
                    SwapChainStream s = activeList[i];
                    if (s.IsStale(nowWallMs)) continue;
                    if (s.RecentFrameCount > bestCount)
                    {
                        bestCount = s.RecentFrameCount;
                        primary = s;
                    }
                }

                return primary is not null ? primary.CopyRecentIntervals(destination) : 0;
            }
        }

        public bool IsStale(double nowWallMs)
        {
            lock (_lock)
            {
                return nowWallMs - _lastAnyWallMs > StaleWallMs;
            }
        }

        private static SwapChainStream GetOrCreateStream(List<SwapChainStream> list, ulong key, double wallMs)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Key == key) return list[i];
            }

            if (list.Count >= MaxStreams)
            {
                int oldestIdx = 0;
                double oldestWall = list[0].LastWallMs;
                for (int i = 1; i < list.Count; i++)
                {
                    if (list[i].LastWallMs < oldestWall)
                    {
                        oldestWall = list[i].LastWallMs;
                        oldestIdx = i;
                    }
                }
                list.RemoveAt(oldestIdx);
            }

            var created = new SwapChainStream(key);
            list.Add(created);
            return created;
        }
    }

    internal sealed class SwapChainStream
    {
        private const int MaxIntervals = 1024;
        private readonly Queue<double> _timestampsQpcMs = new(256);
        private readonly double[] _intervalsMs = new double[MaxIntervals];
        private int _intervalWriteIdx;
        private int _intervalCount;
        private double _lastQpcMs = double.NegativeInfinity;
        private double _lastWallMs = double.NegativeInfinity;

        public ulong Key { get; }
        public double LastWallMs => _lastWallMs;
        public int RecentFrameCount => _timestampsQpcMs.Count;

        public SwapChainStream(ulong key)
        {
            Key = key;
        }

        public void Record(double qpcMs, double wallMs)
        {
            if (_lastQpcMs > double.NegativeInfinity)
            {
                double dt = qpcMs - _lastQpcMs;
                if (dt < 0)
                {
                    // Clock reset
                    _timestampsQpcMs.Clear();
                    _intervalCount = 0;
                    _intervalWriteIdx = 0;
                }
                else if (dt < 0.20)
                {
                    // Ignore <0.20ms (>5000 FPS) sub-frame driver duplicate submits on same stream
                    return;
                }
                else if (dt <= 1000.0)
                {
                    _intervalsMs[_intervalWriteIdx] = dt;
                    _intervalWriteIdx = (_intervalWriteIdx + 1) & (MaxIntervals - 1);
                    if (_intervalCount < MaxIntervals) _intervalCount++;
                }
                else
                {
                    // A loading gap starts a fresh measurement window for FPS and lows.
                    _timestampsQpcMs.Clear();
                    _intervalCount = 0;
                    _intervalWriteIdx = 0;
                }
            }

            _lastQpcMs = qpcMs;
            _lastWallMs = wallMs;
            _timestampsQpcMs.Enqueue(qpcMs);
            TrimOld(qpcMs);
        }

        public bool IsStale(double nowWallMs) => nowWallMs - _lastWallMs > StaleWallMs;

        public FpsSample ComputeSample(double nowWallMs)
        {
            double wallAgeMs = nowWallMs - _lastWallMs;
            if (wallAgeMs > StaleWallMs)
            {
                return default;
            }

            TrimOld(_lastQpcMs);
            int count = _timestampsQpcMs.Count;
            if (count < 3)
            {
                return default;
            }

            double oldest = _timestampsQpcMs.Peek();
            double spanMs = _lastQpcMs - oldest;
            if (spanMs < 200.0)
            {
                return default;
            }

            // Extend span smoothly only if kernel delivery stalled past 1.25s (real game freeze)
            double effectiveSpanMs = wallAgeMs > 1250.0 ? spanMs + (wallAgeMs - 1050.0) : spanMs;
            double exactFps = (count - 1) * 1000.0 / effectiveSpanMs;
            int fps = Math.Clamp((int)Math.Round(exactFps), 1, 9999);
            double frameTimeMs = effectiveSpanMs / (count - 1);

            int? onePctLow = null;
            int? pointOnePctLow = null;
            // Only report percentiles once enough actual frame intervals exist.
            // Bounded stack storage avoids allocating a new array on each telemetry tick.
            if (_intervalCount >= 100)
            {
                Span<double> sorted = stackalloc double[_intervalCount];
                _intervalsMs.AsSpan(0, _intervalCount).CopyTo(sorted);
                sorted.Sort();

                int worst1Count = Math.Max(1, (int)Math.Ceiling(_intervalCount * 0.01));
                double worst1Sum = 0;
                for (int i = _intervalCount - worst1Count; i < _intervalCount; i++)
                {
                    worst1Sum += sorted[i];
                }
                double avgWorst1Dt = worst1Sum / worst1Count;
                if (avgWorst1Dt > 0.1)
                {
                    onePctLow = Math.Clamp((int)Math.Round(1000.0 / avgWorst1Dt), 1, fps);
                }

                if (_intervalCount < 1000)
                    return new FpsSample(fps, onePctLow, null, frameTimeMs);

                int worst01Count = Math.Max(1, (int)Math.Ceiling(_intervalCount * 0.001));
                double worst01Sum = 0;
                for (int i = _intervalCount - worst01Count; i < _intervalCount; i++)
                {
                    worst01Sum += sorted[i];
                }
                double avgWorst01Dt = worst01Sum / worst01Count;
                if (avgWorst01Dt > 0.1)
                {
                    int cap = onePctLow ?? fps;
                    pointOnePctLow = Math.Clamp((int)Math.Round(1000.0 / avgWorst01Dt), 1, cap);
                }
            }

            return new FpsSample(fps, onePctLow, pointOnePctLow, frameTimeMs);
        }

        public int CopyRecentIntervals(Span<float> destination)
        {
            int take = Math.Min(destination.Length, _intervalCount);
            if (take <= 0) return 0;

            int startIdx = (_intervalWriteIdx - take + MaxIntervals) & (MaxIntervals - 1);
            for (int i = 0; i < take; i++)
            {
                destination[i] = (float)_intervalsMs[(startIdx + i) & (MaxIntervals - 1)];
            }
            return take;
        }

        private void TrimOld(double newestQpcMs)
        {
            double cutoff = newestQpcMs - RollingWindowMs;
            while (_timestampsQpcMs.Count > 0 && (_timestampsQpcMs.Peek() < cutoff || _timestampsQpcMs.Count > 2048))
            {
                _timestampsQpcMs.Dequeue();
            }
        }
    }
}
