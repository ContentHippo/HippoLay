#if WINDOWS
using System.Diagnostics;
using System.Security.Principal;
using SteamMetricsOverlay.UI;

namespace SteamMetricsOverlay;

internal static class Program
{
    private const string SingleInstanceMutexName = "Global\\SteamMetricsOverlay_SingleInstance_Mutex";
    private const string ElevatedTaskName = "HippoLayElevated";

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Services.AppLogger.Error("UI Thread", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Services.AppLogger.Error("AppDomain", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Services.AppLogger.Error("BackgroundTask", e.Exception);
            e.SetObserved();
        };

        if (args.Contains("--register-elevated", StringComparer.OrdinalIgnoreCase) && IsRunningAsAdministrator())
        {
            RegisterElevatedTask();
        }
        else if (!IsRunningAsAdministrator()
                 && !args.Contains("--no-elevate", StringComparer.OrdinalIgnoreCase)
                 && !args.Contains("--elevated-hop", StringComparer.OrdinalIgnoreCase))
        {
            var settings = new Services.SettingsService().Load();
            if (!settings.SafeAntiCheatMode && TryRunElevatedTask())
            {
                return;
            }
        }

        Services.AppLogger.Info($"HippoLay v{Services.UpdateService.CurrentVersion.Major}.{Services.UpdateService.CurrentVersion.Minor}.{Services.UpdateService.CurrentVersion.Build} started (Admin={IsRunningAsAdministrator()})");
        Services.UpdateService.CleanupStaleUpdateFiles();

        Mutex? mutex = null;
        bool createdNew = false;
        for (int attempt = 0; attempt < 15; attempt++)
        {
            mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out createdNew);
            if (createdNew) break;
            mutex.Dispose();
            mutex = null;
            Thread.Sleep(150);
        }

        using (mutex)
        {
            if (!createdNew)
            {
                Services.AppLogger.Info("Another HippoLay instance is already running; broadcasting show window.");
                uint showMsg = NativeMethods.RegisterWindowMessage("HippoLay_ShowWindow_Msg");
                if (showMsg != 0)
                {
                    NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, showMsg, IntPtr.Zero, IntPtr.Zero);
                }
                return;
            }

            try
            {
                Application.Run(new TrayApplicationContext());
            }
            catch (Exception ex)
            {
                Services.AppLogger.Error("Main Application.Run", ex);
                MessageBox.Show($"HippoLay encountered a startup error:\n\n{ex.Message}", "HippoLay Startup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    public static bool IsRunningAsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static void EnableOneTimeElevatedSensors()
    {
        try
        {
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--register-elevated",
                UseShellExecute = true,
                Verb = "runas"
            });
            Application.Exit();
        }
        catch (Exception ex)
        {
            Services.AppLogger.Error("EnableOneTimeElevatedSensors", ex);
        }
    }

    private static bool TryRunElevatedTask()
    {
        try
        {
            var beforePids = Process.GetProcessesByName("Hippolay").Select(p => p.Id).ToHashSet();
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Run /TN \"{ElevatedTaskName}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
            if (proc is null) return false;
            proc.WaitForExit(1500);
            if (proc.ExitCode != 0) return false;

            // Verify the elevated child process actually launched before exiting the starter process
            for (int i = 0; i < 20; i++)
            {
                Thread.Sleep(120);
                if (Process.GetProcessesByName("Hippolay").Any(p => !beforePids.Contains(p.Id)))
                {
                    return true;
                }
            }

            Services.AppLogger.Info("HippoLayElevated task queued but no elevated process appeared; continuing in current process.");
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void RegisterElevatedTask()
    {
        try
        {
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Create /F /TN \"{ElevatedTaskName}\" /TR \"\\\"{exe}\\\" --elevated-hop\" /SC ONCE /ST 00:00 /RL HIGHEST /IT",
                CreateNoWindow = true,
                UseShellExecute = false
            });
            proc?.WaitForExit(2000);
            Services.AppLogger.Info($"Registered {ElevatedTaskName} task (ExitCode={proc?.ExitCode})");
        }
        catch (Exception ex)
        {
            Services.AppLogger.Error("RegisterElevatedTask", ex);
        }
    }
}
#endif
