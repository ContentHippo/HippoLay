namespace HippoLay.Models;

public readonly record struct SystemMetrics(
    int? Fps,
    float? GpuTempC,
    float? GpuUsagePct,
    float? CpuTempC,
    float? CpuUsagePct,
    float? RamUsedGb,
    float? RamTotalGb,
    float? RamUsagePct,
    bool IsEtwActive,
    string? ActiveProcessName = null,
    bool IsGameDetected = false,
    int? PingMs = null,
    float? NetDownMbps = null,
    float? NetUpMbps = null,
    bool IsIntegratedGpu = false,
    string? GpuName = null,
    string? CpuName = null,
    int? OnePctLowFps = null,
    float? FrameTimeMs = null
);
