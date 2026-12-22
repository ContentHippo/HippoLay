using System.Drawing;
using System.Text;
using HippoLay.Models;

namespace HippoLay.Services;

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

    private static readonly HashSet<string> AlwaysExcludedExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "opera_gx.exe",
        "brave.exe", "vivaldi.exe", "arc.exe", "zen.exe", "waterfox.exe", "librewolf.exe",
        "discord.exe", "discordptb.exe", "discordcanary.exe", "spotify.exe", "vlc.exe",
        "mpc-hc64.exe", "steam.exe", "steamwebhelper.exe", "epicgameslauncher.exe", "epicwebhelper.exe",
        "eadesktop.exe", "ealauncher.exe", "battle.net.exe", "upc.exe", "galaxyclient.exe",
        "riotclientservices.exe", "obs64.exe", "obs32.exe", "streamlabs obs.exe", "wallpaper32.exe",
        "wallpaper64.exe", "webwallpaper32.exe", "applicationframehost.exe", "shellexperiencehost.exe",
        "startmenuexperiencehost.exe", "shellhost.exe", "searchhost.exe", "lockapp.exe",
        "systemsettings.exe", "taskmgr.exe", "code.exe", "devenv.exe", "windowsterminal.exe",
        "wt.exe", "powershell.exe", "pwsh.exe", "cmd.exe", "conhost.exe", "notepad.exe",
        "notepad++.exe", "winword.exe", "excel.exe", "powerpnt.exe", "onenote.exe",
        "teams.exe", "ms-teams.exe", "slack.exe", "zoom.exe", "whatsapp.exe", "whatsapp.root.exe", "telegram.exe", "signal.exe", "messenger.exe", "hippolay.exe", "dwm.exe", "csrss.exe"
    };

    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow", "TaskListThumbnailWnd"
    };

    public GameDetectionService(EtwFpsMonitorService fpsMonitor)
    {
        _fpsMonitor = fpsMonitor;
    }

    public bool ShouldDisplayOverlay(OverlaySettings settings, out string? activeExeName) =>
        ShouldDisplayOverlay(settings, out activeExeName, out _, out _);

    public bool ShouldDisplayOverlay(OverlaySettings settings, out string? activeExeName, out Screen? activeScreen) =>
        ShouldDisplayOverlay(settings, out activeExeName, out activeScreen, out _);

    public bool ShouldDisplayOverlay(OverlaySettings settings, out string? activeExeName, out Screen? activeScreen, out int activePid)
    {
        activeExeName = null;
        activeScreen = null;
        activePid = 0;

        if (!settings.Visible)
        {
            return false;
        }

        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        if (settings.ActivationMode == OverlayActivationMode.AlwaysShow)
        {
            if (fgHwnd != IntPtr.Zero)
            {
                _ = NativeMethods.GetWindowThreadProcessId(fgHwnd, out uint rawPid);
                int fgPid = (int)rawPid;
                if (fgPid > 4 && fgPid != _ownPid)
                {
                    (_, string? fgExe) = ResolveProcessInfo(fgHwnd, fgPid);
                    if (!string.IsNullOrEmpty(fgExe) &&
                        !fgExe.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase) &&
                        !fgExe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) &&
                        !fgExe.Equals("csrss.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        activePid = fgPid;
                        activeExeName = fgExe;
                        activeScreen = Screen.FromHandle(fgHwnd);
                    }
                }
            }
            return true;
        }

        if (fgHwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(fgHwnd) || NativeMethods.IsIconic(fgHwnd))
        {
            return false;
        }

        var clsSb = new StringBuilder(128);
        if (NativeMethods.GetClassName(fgHwnd, clsSb, clsSb.Capacity) > 0 && ShellWindowClasses.Contains(clsSb.ToString()))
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

        // 1. Non-game apps (browsers, desktop shell, launchers, terminals, editors) never trigger game overlay
        if (AlwaysExcludedExes.Contains(exeName) ||
            settings.ExcludedExes.Any(e => exeName.Equals(e, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // 2. Explicit user/known game executable list (with live-3D guard for shared runtimes like javaw.exe)
        if (settings.CustomGameExes.Any(c => exeName.Equals(c, StringComparison.OrdinalIgnoreCase)))
        {
            if (exeName.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase) && !_fpsMonitor.IsPidPresenting(pid))
            {
                return false;
            }
            activeScreen = Screen.FromHandle(fgHwnd);
            activePid = pid;
            return true;
        }

        // 3. Steam / Epic / GOG / Ubisoft / EA / Battle.net / Riot / Xbox library paths
        if (!string.IsNullOrEmpty(exePath))
        {
            foreach (string keyword in settings.GamePathKeywords)
            {
                if (!string.IsNullOrWhiteSpace(keyword) &&
                    exePath.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    activeScreen = Screen.FromHandle(fgHwnd);
                    activePid = pid;
                    return true;
                }
            }
        }

        // 4. In Smart Auto-Detect mode, only attach to fullscreen/borderless non-system windows actively presenting 3D frames
        if (settings.ActivationMode == OverlayActivationMode.GamesAutoDetect)
        {
            bool isSystemDir = !string.IsNullOrEmpty(exePath) &&
                (exePath.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase) ||
                 exePath.Contains(@"\Microsoft\", StringComparison.OrdinalIgnoreCase));

            if (!isSystemDir && _fpsMonitor.IsPidPresenting(pid) && IsFullscreenOrBorderless(fgHwnd))
            {
                activeScreen = Screen.FromHandle(fgHwnd);
                activePid = pid;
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
