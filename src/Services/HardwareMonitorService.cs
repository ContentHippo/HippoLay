using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace HippoLay.Services;

public sealed class HardwareMonitorService : IDisposable
{
    private readonly Computer _computer;
    private readonly UpdateVisitor _visitor = new();
    private readonly object _sync = new();
    private readonly Stopwatch _netClock = Stopwatch.StartNew();
    private long _lastRxBytes;
    private long _lastTxBytes;
    private double _lastNetSampleMs;
    private long _lastPingMsTick = -5000;
    private int? _cachedPingMs;
    private long _lastSysIdle;
    private long _lastSysKernel;
    private long _lastSysUser;
    private string? _nvidiaSmiPath;
    private bool _nvidiaSmiChecked;
    private readonly List<PerformanceCounter> _acpiTempCounters = [];
    private bool _acpiCounterChecked;
    private PerformanceCounterCategory? _gpuEngineCat;
    private readonly List<PerformanceCounter> _gpuEngineCounters = [];
    private long _gpuEngineLastRefreshTick = -60000;
    private bool _gpuEngineChecked;
    private bool _isIntegratedGpu;
    private string? _gpuName;
    private string? _cpuName;
    private long _lastStoragePollTick = -60000;
    private float? _cachedSsdTempC;
    private float? _cachedDriveFreeGb;
    private float? _cachedDriveTotalGb;
    private string? _cachedDriveLabel;
    private bool _opened;
    private bool _disposed;
    private bool _cpuDiagLogged;

    public HardwareMonitorService(bool safeAntiCheatMode = false)
    {
        _computer = new Computer
        {
            IsCpuEnabled = !safeAntiCheatMode,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = !safeAntiCheatMode,
            IsControllerEnabled = false,
            IsNetworkEnabled = false,
            IsStorageEnabled = !safeAntiCheatMode
        };

        try
        {
            _computer.Open();
            _opened = true;
            AppLogger.Info($"LibreHardwareMonitor opened (SafeAntiCheat={safeAntiCheatMode}, Hardware={_computer.Hardware.Count})");
        }
        catch (Exception ex)
        {
            _opened = false;
            AppLogger.Error("LibreHardwareMonitor.Open", ex);
        }
    }

    public HardwareSnapshot Poll()
    {
        float? cpuTemp = null;
        float? cpuLoad = null;
        float? cpuPowerW = null;
        float? cpuClockMhz = null;
        float? gpuTemp = null;
        float? gpuLoad = null;
        float? gpuVramUsedGb = null;
        float? gpuVramTotalGb = null;
        float? gpuPowerW = null;
        float? gpuClockMhz = null;
        float? gpuFanPct = null;
        float? ramUsedGb = null;
        float? ramTotalGb = null;
        float? ramLoadPct = null;

        long nowTick = Environment.TickCount64;
        bool pollStorageNow = (nowTick - _lastStoragePollTick) >= 15000;
        if (pollStorageNow) _lastStoragePollTick = nowTick;

        lock (_sync)
        {
            if (_disposed)
            {
                return default;
            }

            if (_opened)
            {
                try
                {
                    _visitor.IncludeStorage = pollStorageNow;
                    _computer.Accept(_visitor);

                    ReadCpuSensors(out cpuTemp, out cpuLoad, out cpuPowerW, out cpuClockMhz);
                    ReadBestGpuSensors(out gpuTemp, out gpuLoad, out gpuVramUsedGb, out gpuVramTotalGb, out gpuPowerW, out gpuClockMhz, out gpuFanPct);
                    ReadMemorySensors(out ramUsedGb, out ramTotalGb, out ramLoadPct);
                    if (pollStorageNow)
                    {
                        ReadStorageTempLocked();
                    }
                }
                catch
                {
                    // Continue gracefully; Win32 fallback still supplies RAM
                }
            }
        }

        if (pollStorageNow || _cachedDriveTotalGb is null)
        {
            RefreshDriveSpaceCache();
        }

        // Fallbacks when WinRing0 / kernel sensor driver is blocked (e.g. Windows 11 HVCI)
        cpuLoad ??= ReadWin32CpuUsage();

        if (cpuTemp is null && _opened)
        {
            cpuTemp = ReadMotherboardCpuTempFallback();
        }

        cpuTemp ??= ReadWindowsAcpiThermalZoneTemp();
        cpuTemp ??= ReadHWiNfoAndWmiCpuTempFallback();

        if (cpuTemp is null && !_cpuDiagLogged)
        {
            _cpuDiagLogged = true;
            LogCpuDiagnosticsOnce();
        }

        if (gpuTemp is null || gpuLoad is null)
        {
            TryReadNvidiaSmi(out float? nvTemp, out float? nvLoad);
            gpuTemp ??= nvTemp;
            gpuLoad ??= nvLoad;
        }

        gpuLoad ??= ReadWindowsGpuEngineUsage();

        // Prefer Win32 GlobalMemoryStatusEx (always exact GiB across all Windows/LHM versions)
        ReadWin32Memory(out float? wUsed, out float? wTotal, out float? wPct);
        ramUsedGb = wUsed ?? ramUsedGb;
        ramTotalGb = wTotal ?? ramTotalGb;
        ramLoadPct = wPct ?? ramLoadPct;

        ReadNetworkTelemetry(out int? pingMs, out float? downMbps, out float? upMbps);

        bool isIgpu = _isIntegratedGpu;
        _cpuName ??= ReadRegistryCpuName();
        _gpuName ??= ReadRegistryGpuName();

        return new HardwareSnapshot(
            GpuTempC: gpuTemp,
            GpuUsagePct: gpuLoad,
            CpuTempC: cpuTemp,
            CpuUsagePct: cpuLoad,
            RamUsedGb: ramUsedGb,
            RamTotalGb: ramTotalGb,
            RamUsagePct: ramLoadPct,
            PingMs: pingMs,
            NetDownMbps: downMbps,
            NetUpMbps: upMbps,
            IsIntegratedGpu: isIgpu,
            GpuName: _gpuName,
            CpuName: _cpuName,
            GpuVramUsedGb: gpuVramUsedGb,
            GpuVramTotalGb: gpuVramTotalGb,
            GpuPowerW: gpuPowerW,
            GpuClockMhz: gpuClockMhz,
            GpuFanPct: gpuFanPct,
            CpuPowerW: cpuPowerW,
            CpuClockMhz: cpuClockMhz,
            SsdTempC: _cachedSsdTempC,
            DriveFreeGb: _cachedDriveFreeGb,
            DriveTotalGb: _cachedDriveTotalGb,
            DriveLabel: _cachedDriveLabel
        );
    }

    private void ReadNetworkTelemetry(out int? pingMs, out float? downMbps, out float? upMbps)
    {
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
                {
                    continue;
                }

                IPv4InterfaceStatistics stats = ni.GetIPv4Statistics();
                rx += stats.BytesReceived;
                tx += stats.BytesSent;
            }

            double nowMs = _netClock.Elapsed.TotalMilliseconds;
            if (_lastNetSampleMs > 0)
            {
                double dtSec = Math.Max(0.2, (nowMs - _lastNetSampleMs) / 1000.0);
                long dRx = Math.Max(0, rx - _lastRxBytes);
                long dTx = Math.Max(0, tx - _lastTxBytes);
                downMbps = (float)(dRx * 8.0 / 1_000_000.0 / dtSec);
                upMbps = (float)(dTx * 8.0 / 1_000_000.0 / dtSec);
            }

            _lastRxBytes = rx;
            _lastTxBytes = tx;
            _lastNetSampleMs = nowMs;
        }
        catch
        {
            // Ignore NIC query errors
        }

        long pingNow = _netClock.ElapsedMilliseconds;
        if (pingNow - _lastPingMsTick >= 2500)
        {
            _lastPingMsTick = pingNow;
            try
            {
                using var ping = new Ping();
                PingReply reply = ping.Send("1.1.1.1", 600);
                _cachedPingMs = reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : null;
            }
            catch
            {
                _cachedPingMs = null;
            }
        }

        pingMs = _cachedPingMs;
    }

    private void ReadCpuSensors(out float? tempC, out float? loadPct, out float? powerW, out float? clockMhz)
    {
        tempC = null;
        loadPct = null;
        powerW = null;
        clockMhz = null;

        IHardware? cpu = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        if (cpu is null)
        {
            return;
        }
        if (!string.IsNullOrWhiteSpace(cpu.Name)) _cpuName = cpu.Name.Trim();

        List<ISensor> sensors = EnumerateAllSensors(cpu).ToList();

        // CPU usage: prefer "CPU Total"
        ISensor? totalLoad = sensors.FirstOrDefault(s =>
            s.SensorType == SensorType.Load &&
            s.Value.HasValue &&
            s.Name.Equals("CPU Total", StringComparison.OrdinalIgnoreCase));

        loadPct = totalLoad?.Value
            ?? sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Value.HasValue)?.Value;

        // CPU temperature: prefer package/die sensors across Intel (incl. Core Ultra) & AMD Ryzen
        string[] preferredTempNames =
        [
            "Core (Tctl/Tdie)",
            "CPU (Tctl/Tdie)",
            "Tctl/Tdie",
            "CPU Package",
            "Package",
            "Core Average",
            "Core Max",
            "Tdie",
            "Tctl",
            "CCD1 (Tdie)",
            "CCD2 (Tdie)",
            "SoC"
        ];

        foreach (string name in preferredTempNames)
        {
            ISensor? match = sensors.FirstOrDefault(s =>
                s.SensorType == SensorType.Temperature &&
                s.Value.HasValue &&
                s.Value.Value > 0f &&
                s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

            if (match?.Value is float v)
            {
                tempC = v;
                break;
            }
        }

        if (tempC is null)
        {
            // Fallback: highest positive core temperature
            var coreTemps = sensors
                .Where(s => s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value.Value > 0f)
                .Select(s => s.Value!.Value)
                .ToList();

            if (coreTemps.Count > 0)
            {
                tempC = coreTemps.Max();
            }
        }

        string[] preferredCpuPower = ["CPU Package", "Package", "CPU PPT", "Cores (SMU)"];
        foreach (string name in preferredCpuPower)
        {
            ISensor? p = sensors.FirstOrDefault(s =>
                s.SensorType == SensorType.Power &&
                s.Value is > 0.5f and < 1200f &&
                s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (p?.Value is float pw) { powerW = pw; break; }
        }
        powerW ??= sensors.FirstOrDefault(s => s.SensorType == SensorType.Power && s.Value is > 0.5f and < 1200f)?.Value;

        var coreClocks = sensors
            .Where(s => s.SensorType == SensorType.Clock &&
                        s.Value is > 200f and < 9500f &&
                        !s.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase))
            .Select(s => s.Value!.Value)
            .ToList();
        if (coreClocks.Count > 0)
        {
            clockMhz = coreClocks.Max();
        }
    }

    private void ReadBestGpuSensors(
        out float? tempC,
        out float? loadPct,
        out float? vramUsedGb,
        out float? vramTotalGb,
        out float? powerW,
        out float? clockMhz,
        out float? fanPct)
    {
        tempC = null;
        loadPct = null;
        vramUsedGb = null;
        vramTotalGb = null;
        powerW = null;
        clockMhz = null;
        fanPct = null;

        var gpus = _computer.Hardware
            .Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
            .ToList();

        if (gpus.Count == 0)
        {
            return;
        }

        // Prefer discrete GPU (NVIDIA/AMD) or whichever GPU has the highest active load
        IHardware? bestGpu = null;
        float bestScore = float.MinValue;

        foreach (IHardware gpu in gpus)
        {
            ReadSingleGpuSensors(gpu, out float? t, out float? l, out float? vu, out float? vt, out float? pw, out float? clk, out float? fan);
            bool isDiscrete = IsDiscreteGpu(gpu);
            float discreteBonus = isDiscrete ? 1000f : 0f;
            float activeScore = discreteBonus + (l ?? 0f) + (t.HasValue ? 10f : 0f);
            if (activeScore > bestScore)
            {
                bestScore = activeScore;
                bestGpu = gpu;
                tempC = t;
                loadPct = l;
                vramUsedGb = vu;
                vramTotalGb = vt;
                powerW = pw;
                clockMhz = clk;
                fanPct = fan;
            }
        }

        _isIntegratedGpu = bestGpu is not null && !IsDiscreteGpu(bestGpu);
        if (bestGpu is not null && !string.IsNullOrWhiteSpace(bestGpu.Name)) _gpuName = bestGpu.Name.Trim();
    }

    private static string? ReadRegistryCpuName()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string? raw = key?.GetValue("ProcessorNameString") as string;
            return string.IsNullOrWhiteSpace(raw) ? null : string.Join(' ', raw.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadRegistryGpuName()
    {
        try
        {
            using var baseKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (baseKey is null) return null;
            string? fallback = null;
            foreach (string sub in baseKey.GetSubKeyNames())
            {
                if (!int.TryParse(sub, out _)) continue;
                using var adapter = baseKey.OpenSubKey(sub);
                string? desc = adapter?.GetValue("DriverDesc") as string;
                if (string.IsNullOrWhiteSpace(desc) || desc.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;
                if (desc.Contains("RTX", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("GTX", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("RX ", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Arc ", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                {
                    return desc.Trim();
                }
                fallback ??= desc.Trim();
            }
            return fallback;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsDiscreteGpu(IHardware gpu)
    {
        if (gpu.HardwareType == HardwareType.GpuNvidia)
        {
            return true;
        }

        if (gpu.HardwareType == HardwareType.GpuIntel)
        {
            // Intel Arc A-series / B-series dGPUs (e.g. A770, B580) are discrete; Arc 130V/140V/UHD/Iris are integrated
            return gpu.Name.Contains("A3", StringComparison.OrdinalIgnoreCase) ||
                   gpu.Name.Contains("A5", StringComparison.OrdinalIgnoreCase) ||
                   gpu.Name.Contains("A7", StringComparison.OrdinalIgnoreCase) ||
                   gpu.Name.Contains("B5", StringComparison.OrdinalIgnoreCase);
        }

        // AMD: integrated APUs usually report "Radeon(TM) Graphics" or "Vega" without RX/Pro/XT
        if (gpu.HardwareType == HardwareType.GpuAmd)
        {
            return gpu.Name.Contains("RX ", StringComparison.OrdinalIgnoreCase) ||
                   gpu.Name.Contains("Pro ", StringComparison.OrdinalIgnoreCase) ||
                   gpu.Name.Contains("XT", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static void ReadSingleGpuSensors(
        IHardware gpu,
        out float? tempC,
        out float? loadPct,
        out float? vramUsedGb,
        out float? vramTotalGb,
        out float? powerW,
        out float? clockMhz,
        out float? fanPct)
    {
        tempC = null;
        loadPct = null;
        vramUsedGb = null;
        vramTotalGb = null;
        powerW = null;
        clockMhz = null;
        fanPct = null;

        List<ISensor> sensors = EnumerateAllSensors(gpu).ToList();

        string[] preferredTempNames =
        [
            "GPU Core",
            "GPU Edge",
            "GPU Junction",
            "GPU Hot Spot",
            "GPU Package",
            "GPU Temperature"
        ];
        foreach (string name in preferredTempNames)
        {
            ISensor? match = sensors.FirstOrDefault(s =>
                s.SensorType == SensorType.Temperature &&
                s.Value.HasValue &&
                s.Value.Value > 0f &&
                s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

            if (match?.Value is float v)
            {
                tempC = v;
                break;
            }
        }

        tempC ??= sensors
            .FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value.Value > 0f)
            ?.Value;

        string[] preferredLoadNames = ["GPU Core", "D3D 3D", "GPU Shader"];
        foreach (string name in preferredLoadNames)
        {
            ISensor? match = sensors.FirstOrDefault(s =>
                s.SensorType == SensorType.Load &&
                s.Value.HasValue &&
                s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

            if (match?.Value is float v)
            {
                loadPct = v;
                break;
            }
        }

        loadPct ??= sensors
            .FirstOrDefault(s => s.SensorType == SensorType.Load && s.Value.HasValue)
            ?.Value;

        static float VramToGiB(float val) =>
            val > 1_048_576f ? val / (1024f * 1024f * 1024f) :
            val > 256f ? val / 1024f :
            val;

        string[] vramUsedNames = ["GPU Memory Used", "D3D Dedicated Memory Used"];
        foreach (string name in vramUsedNames)
        {
            ISensor? m = sensors.FirstOrDefault(s =>
                s.SensorType == SensorType.Data &&
                s.Value is > 0f &&
                s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (m?.Value is float mv)
            {
                vramUsedGb = VramToGiB(mv);
                break;
            }
        }

        ISensor? vtSensor = sensors.FirstOrDefault(s =>
            s.SensorType == SensorType.Data &&
            s.Value is > 0f &&
            s.Name.Equals("GPU Memory Total", StringComparison.OrdinalIgnoreCase));
        if (vtSensor?.Value is float tv)
        {
            vramTotalGb = VramToGiB(tv);
        }

        string[] gpuPowerNames = ["GPU Package", "GPU Power", "GPU Total", "GPU Core", "GPU Board Power"];
        foreach (string name in gpuPowerNames)
        {
            ISensor? p = sensors.FirstOrDefault(s =>
                s.SensorType == SensorType.Power &&
                s.Value is > 0.5f and < 2000f &&
                s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (p?.Value is float pw) { powerW = pw; break; }
        }
        powerW ??= sensors.FirstOrDefault(s => s.SensorType == SensorType.Power && s.Value is > 0.5f and < 2000f)?.Value;

        clockMhz = sensors.FirstOrDefault(s =>
            s.SensorType == SensorType.Clock &&
            s.Value is > 50f and < 6000f &&
            s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))?.Value;

        fanPct = sensors.FirstOrDefault(s =>
            s.SensorType == SensorType.Control &&
            s.Value is >= 0f and <= 100f &&
            s.Name.Contains("Fan", StringComparison.OrdinalIgnoreCase))?.Value;
    }

    private void ReadStorageTempLocked()
    {
        float? bestTemp = null;
        foreach (IHardware hw in _computer.Hardware)
        {
            if (hw.HardwareType != HardwareType.Storage) continue;
            foreach (ISensor s in EnumerateAllSensors(hw))
            {
                if (s.SensorType == SensorType.Temperature && s.Value is > 0f and < 120f)
                {
                    bestTemp = s.Value.Value;
                    break;
                }
            }
            if (bestTemp.HasValue) break;
        }
        _cachedSsdTempC = bestTemp;
    }

    private void RefreshDriveSpaceCache()
    {
        try
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var di = new DriveInfo(sysRoot);
            if (di.IsReady && di.TotalSize > 0)
            {
                _cachedDriveFreeGb = (float)(di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0));
                _cachedDriveTotalGb = (float)(di.TotalSize / (1024.0 * 1024.0 * 1024.0));
                _cachedDriveLabel = sysRoot.TrimEnd('\\');
            }
        }
        catch { }
    }

    private void ReadMemorySensors(out float? usedGb, out float? totalGb, out float? loadPct)
    {
        usedGb = null;
        totalGb = null;
        loadPct = null;

        IHardware? mem = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Memory);
        if (mem is null)
        {
            return;
        }

        List<ISensor> sensors = EnumerateAllSensors(mem).ToList();

        float? used = sensors.FirstOrDefault(s =>
            s.SensorType == SensorType.Data &&
            s.Value.HasValue &&
            s.Name.Equals("Memory Used", StringComparison.OrdinalIgnoreCase))?.Value;

        float? avail = sensors.FirstOrDefault(s =>
            s.SensorType == SensorType.Data &&
            s.Value.HasValue &&
            s.Name.Equals("Memory Available", StringComparison.OrdinalIgnoreCase))?.Value;

        float? load = sensors.FirstOrDefault(s =>
            s.SensorType == SensorType.Load &&
            s.Value.HasValue &&
            s.Name.Equals("Memory", StringComparison.OrdinalIgnoreCase))?.Value;

        static float ToGiB(float val) =>
            val > 1_048_576f ? val / (1024f * 1024f * 1024f) :
            val > 8192f ? val / 1024f :
            val;

        if (used.HasValue)
        {
            usedGb = ToGiB(used.Value);
        }

        if (used.HasValue && avail.HasValue)
        {
            totalGb = ToGiB(used.Value) + ToGiB(avail.Value);
        }

        if (load.HasValue)
        {
            loadPct = load.Value;
        }
    }

    private static void ReadWin32Memory(out float? usedGb, out float? totalGb, out float? loadPct)
    {
        usedGb = null;
        totalGb = null;
        loadPct = null;

        var status = new NativeMethods.MemoryStatusEx
        {
            dwLength = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>()
        };

        if (!NativeMethods.GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
        {
            return;
        }

        const double bytesPerGiB = 1024.0 * 1024.0 * 1024.0;
        double total = status.ullTotalPhys / bytesPerGiB;
        double used = (status.ullTotalPhys - status.ullAvailPhys) / bytesPerGiB;

        totalGb = (float)total;
        usedGb = (float)used;
        loadPct = (float)(used / total * 100.0);
    }

    private float? ReadWin32CpuUsage()
    {
        if (!NativeMethods.GetSystemTimes(out long idle, out long kernel, out long user))
        {
            return null;
        }

        long prevIdle = _lastSysIdle;
        long prevKernel = _lastSysKernel;
        long prevUser = _lastSysUser;

        _lastSysIdle = idle;
        _lastSysKernel = kernel;
        _lastSysUser = user;

        if (prevKernel == 0 && prevUser == 0)
        {
            return null;
        }

        long dIdle = idle - prevIdle;
        long dKernel = kernel - prevKernel;
        long dUser = user - prevUser;
        long total = dKernel + dUser;
        if (total <= 0)
        {
            return null;
        }

        double busy = (total - dIdle) * 100.0 / total;
        return (float)Math.Clamp(busy, 0.0, 100.0);
    }

    private float? ReadMotherboardCpuTempFallback()
    {
        lock (_sync)
        {
            float? secondary = null;
            foreach (IHardware hw in _computer.Hardware)
            {
                if (hw.HardwareType != HardwareType.Motherboard) continue;
                foreach (ISensor s in EnumerateAllSensors(hw))
                {
                    if (s.SensorType != SensorType.Temperature || s.Value is not (> 10f and < 115f)) continue;
                    if (s.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
                        s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                        s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                        s.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase) ||
                        s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
                        s.Name.Contains("Socket", StringComparison.OrdinalIgnoreCase))
                    {
                        return s.Value.Value;
                    }

                    if (secondary is null &&
                        (s.Name.Contains("System", StringComparison.OrdinalIgnoreCase) ||
                         s.Name.Contains("VRM", StringComparison.OrdinalIgnoreCase) ||
                         s.Name.Contains("MOS", StringComparison.OrdinalIgnoreCase)))
                    {
                        secondary = s.Value.Value;
                    }
                }
            }
            return secondary;
        }
    }

    private static float? ReadHWiNfoAndWmiCpuTempFallback()
    {
        // 1. HWiNFO64 Shared/Gadget Registry values (if user runs HWiNFO64)
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\HWiNFO64\VSB");
            if (key is not null)
            {
                string[] names = key.GetValueNames();
                for (int i = 0; i < names.Length; i++)
                {
                    if (!names[i].StartsWith("Label", StringComparison.OrdinalIgnoreCase)) continue;
                    string? lbl = key.GetValue(names[i])?.ToString();
                    if (string.IsNullOrWhiteSpace(lbl)) continue;
                    if (lbl.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
                        lbl.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                        lbl.Contains("Tdie", StringComparison.OrdinalIgnoreCase) ||
                        lbl.Contains("Package", StringComparison.OrdinalIgnoreCase))
                    {
                        string idx = names[i]["Label".Length..];
                        string? raw = key.GetValue("ValueRaw" + idx)?.ToString() ?? key.GetValue("Value" + idx)?.ToString();
                        if (!string.IsNullOrWhiteSpace(raw) &&
                            float.TryParse(raw.Split(' ')[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) &&
                            v is > 10f and < 115f)
                        {
                            return v;
                        }
                    }
                }
            }
        }
        catch { }

        // 2. WMI root\WMI MSAcpi_ThermalZoneTemperature (universal ACPI fallback)
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            foreach (System.Management.ManagementObject obj in searcher.Get())
            {
                if (obj["CurrentTemperature"] is uint dk && dk > 2732)
                {
                    float c = (dk - 2732f) / 10f;
                    if (c is > 10f and < 115f) return c;
                }
            }
        }
        catch { }

        return null;
    }

    private void LogCpuDiagnosticsOnce()
    {
        try
        {
            lock (_sync)
            {
                if (!_opened)
                {
                    AppLogger.Info("CPU temp null: LibreHardwareMonitor not opened.");
                    return;
                }

                var sb = new System.Text.StringBuilder();
                foreach (IHardware hw in _computer.Hardware)
                {
                    if (hw.HardwareType is not (HardwareType.Cpu or HardwareType.Motherboard)) continue;
                    sb.Append($"{hw.HardwareType}:{hw.Name}[");
                    int count = 0;
                    foreach (ISensor s in EnumerateAllSensors(hw))
                    {
                        if (s.SensorType == SensorType.Temperature)
                        {
                            if (count++ > 0) sb.Append(", ");
                            sb.Append($"{s.Name}={s.Value?.ToString("0.0") ?? "null"}");
                        }
                    }
                    sb.Append("]; ");
                }
                AppLogger.Info($"CPU temp null diag (IsCpuEnabled={_computer.IsCpuEnabled}, IsMoboEnabled={_computer.IsMotherboardEnabled}): {sb}");
            }
        }
        catch
        {
            // Ignore diagnostic logging errors
        }
    }

    private void TryReadNvidiaSmi(out float? tempC, out float? loadPct)
    {
        tempC = null;
        loadPct = null;

        if (!_nvidiaSmiChecked)
        {
            _nvidiaSmiChecked = true;
            string[] candidates =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")
            ];
            _nvidiaSmiPath = candidates.FirstOrDefault(File.Exists);
        }

        if (string.IsNullOrEmpty(_nvidiaSmiPath))
        {
            return;
        }

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = _nvidiaSmiPath,
                Arguments = "--query-gpu=temperature.gpu,utilization.gpu --format=csv,noheader,nounits",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc is null) return;
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(800);

            string? firstLine = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(firstLine)) return;

            string[] parts = firstLine.Split(',');
            if (parts.Length >= 2)
            {
                if (float.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float t))
                {
                    tempC = t;
                }
                if (float.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float l))
                {
                    loadPct = l;
                }
            }
        }
        catch
        {
            // Ignore nvidia-smi failures
        }
    }

    private float? ReadWindowsAcpiThermalZoneTemp()
    {
        try
        {
            if (!_acpiCounterChecked)
            {
                _acpiCounterChecked = true;
                if (PerformanceCounterCategory.Exists("Thermal Zone Information"))
                {
                    var cat = new PerformanceCounterCategory("Thermal Zone Information");
                    string counterName = cat.CounterExists("High Precision Temperature")
                        ? "High Precision Temperature"
                        : "Temperature";

                    foreach (string inst in cat.GetInstanceNames())
                    {
                        try
                        {
                            var pc = new PerformanceCounter("Thermal Zone Information", counterName, inst, readOnly: true);
                            _ = pc.NextValue();
                            _acpiTempCounters.Add(pc);
                        }
                        catch { }
                    }
                }
            }

            float? bestTemp = null;
            foreach (PerformanceCounter pc in _acpiTempCounters)
            {
                float raw = pc.NextValue();
                double celsius = pc.CounterName.Contains("High Precision", StringComparison.OrdinalIgnoreCase)
                    ? (raw / 10.0) - 273.15
                    : raw - 273.15;
                if (celsius is > 10.0 and < 115.0 && (!bestTemp.HasValue || celsius > bestTemp.Value))
                {
                    bestTemp = (float)celsius;
                }
            }
            return bestTemp;
        }
        catch
        {
            // Ignore thermal counter failures
        }
        return null;
    }

    private float? ReadWindowsGpuEngineUsage()
    {
        try
        {
            if (!_gpuEngineChecked)
            {
                _gpuEngineChecked = true;
                if (PerformanceCounterCategory.Exists("GPU Engine"))
                {
                    _gpuEngineCat = new PerformanceCounterCategory("GPU Engine");
                }
            }

            if (_gpuEngineCat is null)
            {
                return null;
            }

            long now = Environment.TickCount64;
            if (now - _gpuEngineLastRefreshTick >= 30000 || _gpuEngineCounters.Count == 0)
            {
                _gpuEngineLastRefreshTick = now;
                foreach (PerformanceCounter old in _gpuEngineCounters) old.Dispose();
                _gpuEngineCounters.Clear();

                string[] names = _gpuEngineCat.GetInstanceNames();
                foreach (string name in names)
                {
                    if (!name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", name, readOnly: true);
                        _ = pc.NextValue();
                        _gpuEngineCounters.Add(pc);
                        if (_gpuEngineCounters.Count >= 10) break;
                    }
                    catch { }
                }
            }

            float sum = 0f;
            int valid = 0;
            for (int i = _gpuEngineCounters.Count - 1; i >= 0; i--)
            {
                try
                {
                    sum += _gpuEngineCounters[i].NextValue();
                    valid++;
                }
                catch
                {
                    _gpuEngineCounters[i].Dispose();
                    _gpuEngineCounters.RemoveAt(i);
                }
            }

            if (valid > 0)
            {
                return Math.Clamp(sum, 0f, 100f);
            }
        }
        catch
        {
            // Ignore GPU Engine counter errors
        }
        return null;
    }

    private static IEnumerable<ISensor> EnumerateAllSensors(IHardware hardware)
    {
        foreach (ISensor sensor in hardware.Sensors)
        {
            yield return sensor;
        }

        foreach (IHardware sub in hardware.SubHardware)
        {
            foreach (ISensor sensor in EnumerateAllSensors(sub))
            {
                yield return sensor;
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (PerformanceCounter c in _acpiTempCounters) c.Dispose();
            _acpiTempCounters.Clear();
            foreach (PerformanceCounter c in _gpuEngineCounters) c.Dispose();
            _gpuEngineCounters.Clear();
            if (_opened)
            {
                try
                {
                    _computer.Close();
                }
                catch
                {
                    // Ignore close errors during shutdown
                }
            }
        }
    }

    private sealed class UpdateVisitor : IVisitor
    {
        public bool IncludeStorage { get; set; } = true;

        public void VisitComputer(IComputer computer) => computer.Traverse(this);

        public void VisitHardware(IHardware hardware)
        {
            if (hardware.HardwareType == HardwareType.Storage && !IncludeStorage)
            {
                return;
            }

            hardware.Update();
            foreach (IHardware subHardware in hardware.SubHardware)
            {
                subHardware.Accept(this);
            }
        }

        public void VisitSensor(ISensor sensor) { }

        public void VisitParameter(IParameter parameter) { }
    }
}

public readonly record struct HardwareSnapshot(
    float? GpuTempC,
    float? GpuUsagePct,
    float? CpuTempC,
    float? CpuUsagePct,
    float? RamUsedGb,
    float? RamTotalGb,
    float? RamUsagePct,
    int? PingMs,
    float? NetDownMbps,
    float? NetUpMbps,
    bool IsIntegratedGpu,
    string? GpuName = null,
    string? CpuName = null,
    float? GpuVramUsedGb = null,
    float? GpuVramTotalGb = null,
    float? GpuPowerW = null,
    float? GpuClockMhz = null,
    float? GpuFanPct = null,
    float? CpuPowerW = null,
    float? CpuClockMhz = null,
    float? SsdTempC = null,
    float? DriveFreeGb = null,
    float? DriveTotalGb = null,
    string? DriveLabel = null
);
