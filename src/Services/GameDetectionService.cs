using System.Drawing;
using System.Text;
using SteamMetricsOverlay.Models;

namespace SteamMetricsOverlay.Services;

/// <summary>
/// Detects whether the current foreground window belongs to a game
/// (Steam, Epic Games, custom game list, or active fullscreen 3D app).
/// Uses PROCESS_QUERY_LIMITED_INFORMATION so anti-cheat games (EAC/BattlEye) work cleanly.
/// </summary>
public sealed class GameDetectionService
{
    private readonly EtwFpsMonitorService _fpsMonitor;
    private readonly int _ownPid = Environment.ProcessId;

    private IntPtr _cachedHwnd;
    private int _cachedPid;
    private string? _cachedExePath;
    private string? _cachedExeName;

    public GameDetectionService(EtwFpsMonitorService fpsMonitor)
    {
        _fpsMonitor = fpsMonitor;
    }

    public bool ShouldDisplayOverlay(OverlaySettings settings, out string? activeExeName)
    {
        activeExeName = null;

        if (!settings.Visible)
        {
            return false;
        }

        if (settings.ActivationMode == OverlayActivationMode.AlwaysShow)
        {
            return true;
        }

        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero)
        {
            return false;
        }

        _ = NativeMethods.GetWindowThreadProcessId(fgHwnd, out uint fgPidUnsigned);
        int pid = (int)fgPidUnsigned;
        if (pid <= 4 || pid == _ownPid)
        {
            return false;
        }

        (string? exePath, string? exeName) = ResolveProcessInfo(fgHwnd, pid);
        activeExeName = exeName;

        if (string.IsNullOrEmpty(exeName))
        {
            return false;
        }

        // 1. Excluded non-game apps (launchers, browsers, desktop shell, editors) never trigger game mode
        foreach (string excluded in settings.ExcludedExes)
        {
            if (exeName.Equals(excluded, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        // 2. Explicit user/known game executable list (Fortnite, Valorant, CS2, custom added games, etc.)
        foreach (string customExe in settings.CustomGameExes)
        {
            if (exeName.Equals(customExe, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // 3. Steam / Epic / GOG / Ubisoft / EA / Battle.net / Riot / Xbox library paths
        if (!string.IsNullOrEmpty(exePath))
        {
            foreach (string keyword in settings.GamePathKeywords)
            {
                if (!string.IsNullOrWhiteSpace(keyword) &&
                    exePath.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        // 4. In Smart Auto-Detect mode, allow fullscreen/borderless windows that are actively presenting 3D frames
        if (settings.ActivationMode == OverlayActivationMode.GamesAutoDetect)
        {
            if (_fpsMonitor.IsPidPresenting(pid) && IsFullscreenOrBorderless(fgHwnd))
            {
                return true;
            }
        }

        return false;
    }

    private (string? ExePath, string? ExeName) ResolveProcessInfo(IntPtr hwnd, int pid)
    {
        if (hwnd == _cachedHwnd && pid == _cachedPid && _cachedExeName is not null)
        {
            return (_cachedExePath, _cachedExeName);
        }

        string? fullPath = QueryExecutablePath(pid);
        string? fileName = string.IsNullOrEmpty(fullPath) ? null : Path.GetFileName(fullPath);

        _cachedHwnd = hwnd;
        _cachedPid = pid;
        _cachedExePath = fullPath;
        _cachedExeName = fileName;

        return (fullPath, fileName);
    }

    private static string? QueryExecutablePath(int pid)
    {
        IntPtr hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (NativeMethods.QueryFullProcessImageName(hProcess, 0, sb, ref size))
            {
                return sb.ToString();
            }
        }
        finally
        {
            NativeMethods.CloseHandle(hProcess);
        }

        return null;
    }

    private static bool IsFullscreenOrBorderless(IntPtr hwnd)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out NativeMethods.Rect rect))
        {
            return false;
        }

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        Screen screen = Screen.FromHandle(hwnd);
        Rectangle bounds = screen.Bounds;

        // Allow 4px tolerance for borderless window frames
        return width >= bounds.Width - 4 && height >= bounds.Height - 4;
    }
}
