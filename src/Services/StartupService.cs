using System.Diagnostics;

namespace SteamMetricsOverlay.Services;

/// <summary>
/// Manages Windows logon auto-start via Task Scheduler (/RL HIGHEST)
/// so the elevated overlay launches silently without a UAC prompt.
/// </summary>
public static class StartupService
{
    private const string TaskName = "SteamMetricsOverlay";

    public static bool IsEnabled()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (proc is null)
            {
                return false;
            }

            proc.WaitForExit(3000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enable)
    {
        try
        {
            string exePath = Environment.ProcessPath ?? Application.ExecutablePath;
            string args = enable
                ? $"/Create /F /TN \"{TaskName}\" /TR \"\\\"{exePath}\\\"\" /SC ONLOGON /RL HIGHEST"
                : $"/Delete /F /TN \"{TaskName}\"";

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (proc is null)
            {
                return false;
            }

            proc.WaitForExit(5000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
