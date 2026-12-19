using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using HippoLay.Models;

namespace HippoLay.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsPath;

    public string SettingsFilePath => _settingsPath;

    public SettingsService()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string dir = Path.Combine(appData, "HippoLay");
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public OverlaySettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                OverlaySettings? loaded = JsonSerializer.Deserialize<OverlaySettings>(json, SerializerOptions);
                if (loaded is not null)
                {
                    // Enforce GitHub-only update source (default: ContentHippo/HippoLay)
                    if (string.IsNullOrWhiteSpace(loaded.UpdateManifestUrl) ||
                        !UpdateService.IsAllowedGitHubSource(loaded.UpdateManifestUrl))
                    {
                        loaded.UpdateManifestUrl = "ContentHippo/HippoLay";
                    }
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to default settings if config is corrupted or unreadable
        }

        return new OverlaySettings();
    }

    public void Save(OverlaySettings settings)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(settings, SerializerOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Ignore transient I/O failures on settings save
        }
    }
}

public sealed record UpdateCheckResult(bool UpdateAvailable, Version? LatestVersion, string? DownloadUrl, string StatusMessage);
public readonly record struct UpdateDownloadProgress(double Percent, long BytesReceived, long TotalBytes, double SpeedMBps);

public static class UpdateService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    public static Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(2, 2, 0, 0);

    public static bool IsAllowedGitHubSource(string input)
    {
        if (TryExtractGitHubRepo(input, out _)) return true;
        if (Uri.TryCreate(input.Trim(), UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    public static string NormalizeDownloadUrl(string input)
    {
        string trimmed = input.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        // Support GitHub shorthand: "owner/repo" or "https://github.com/owner/repo"
        if (TryExtractGitHubRepo(trimmed, out string ownerRepo))
        {
            return $"https://api.github.com/repos/{ownerRepo}/releases/latest";
        }

        if (IsAllowedGitHubSource(trimmed))
        {
            return trimmed;
        }

        return string.Empty;
    }

    public static bool TryExtractGitHubRepo(string input, out string ownerRepo)
    {
        ownerRepo = string.Empty;
        string trimmed = input.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(trimmed)) return false;

        if (Regex.IsMatch(trimmed, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"))
        {
            ownerRepo = trimmed;
            return true;
        }

        Match m = Regex.Match(trimmed, @"^https?://(?:www\.)?github\.com/([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+?)(?:\.git|/releases(?:/latest)?)?$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            ownerRepo = m.Groups[1].Value;
            return true;
        }

        return false;
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(string manifestInput, CancellationToken ct = default)
    {
        string url = NormalizeDownloadUrl(manifestInput);
        if (string.IsNullOrEmpty(url))
        {
            return new UpdateCheckResult(false, null, null, "Set GitHub repo (owner/repo) or release URL first.");
        }

        string curStr = $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("HippoLay-Updater/2.10");
            if (url.Contains("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
            }

            using HttpResponseMessage resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(false, null, null, $"Installed: v{curStr}  |  Check failed (HTTP {(int)resp.StatusCode}).");
            }

            // Read full JSON if GitHub Releases API or small manifest (up to 256 KB); probe first 8 KB for binary EXE/ZIP
            await using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            byte[] buf = new byte[262144];
            int read = 0;
            while (read < buf.Length)
            {
                int n = await stream.ReadAsync(buf.AsMemory(read, buf.Length - read), ct).ConfigureAwait(false);
                if (n <= 0) break;
                read += n;
                if (read >= 2 && ((buf[0] == (byte)'P' && buf[1] == (byte)'K') || (buf[0] == (byte)'M' && buf[1] == (byte)'Z')))
                {
                    return new UpdateCheckResult(true, new Version(99, 0, 0, 0), url, $"Installed: v{curStr}  |  Package ready to install.");
                }
            }
            if (read <= 0)
            {
                return new UpdateCheckResult(false, null, null, $"Installed: v{curStr}  |  Empty response.");
            }

            string body = Encoding.UTF8.GetString(buf, 0, read);
            string trimmedBody = body.TrimStart();

            if (trimmedBody.StartsWith("<", StringComparison.Ordinal))
            {
                return new UpdateCheckResult(false, null, null, $"Installed: v{curStr}  |  Unexpected HTML response.");
            }

            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;

            string? verStr = root.TryGetProperty("tag_name", out JsonElement tagEl)
                ? tagEl.GetString()?.TrimStart('v', 'V')
                : (root.TryGetProperty("version", out JsonElement vEl) ? vEl.GetString() : null);

            string? dlUrl = null;
            if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsEl.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                    string? browserUrl = asset.TryGetProperty("browser_download_url", out JsonElement bEl) ? bEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(browserUrl) &&
                        !string.IsNullOrWhiteSpace(name) &&
                        (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
                    {
                        dlUrl = browserUrl;
                        if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase)) break;
                    }
                }
            }

            dlUrl ??= root.TryGetProperty("downloadUrl", out JsonElement uEl)
                ? uEl.GetString()
                : (root.TryGetProperty("url", out JsonElement u2El) ? u2El.GetString() : null);

            if (!Version.TryParse(verStr, out Version? latest) || string.IsNullOrWhiteSpace(dlUrl))
            {
                return new UpdateCheckResult(false, null, null, $"Installed: v{curStr}  |  Invalid update manifest.");
            }

            string latestStr = $"{latest.Major}.{latest.Minor}.{latest.Build}";
            if (latest > CurrentVersion)
            {
                return new UpdateCheckResult(true, latest, NormalizeDownloadUrl(dlUrl), $"Installed: v{curStr}  |  Available: v{latestStr}");
            }

            return new UpdateCheckResult(false, latest, null, $"Installed: v{curStr}  |  Latest: v{latestStr} (Up to date)");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, null, null, $"Update check error: {ex.Message}");
        }
    }

    private static bool IsInnoSetupInstaller(string exePath)
    {
        try
        {
            byte[] probe = new byte[512 * 1024];
            using FileStream fs = File.OpenRead(exePath);
            int read = fs.Read(probe, 0, probe.Length);
            string text = Encoding.ASCII.GetString(probe, 0, read);
            return text.Contains("Inno Setup", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<(bool Success, string Message)> DownloadAndLaunchSwapAsync(
        string downloadUrl,
        Action requestAppExit,
        Action<UpdateDownloadProgress>? onProgress = null,
        CancellationToken ct = default)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "HippoLayUpdate");
        Directory.CreateDirectory(tempDir);

        string downloadPath = Path.Combine(tempDir, "payload.bin");
        string newExePath = Path.Combine(tempDir, "Hippolay.exe");
        string currentExe = Environment.ProcessPath ?? Application.ExecutablePath;

        try
        {
            if (!IsAllowedGitHubSource(downloadUrl))
            {
                return (false, "Blocked: Updates are restricted to GitHub only.");
            }

            using (var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl))
            {
                req.Headers.UserAgent.ParseAdd("HippoLay-Updater/2.2");
                using HttpResponseMessage resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    return (false, $"Download failed (HTTP {(int)resp.StatusCode}).");
                }

                long totalBytes = resp.Content.Headers.ContentLength ?? -1L;
                await using Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using FileStream dst = File.Create(downloadPath);

                byte[] buffer = new byte[65536];
                long totalRead = 0;
                var sw = Stopwatch.StartNew();
                long lastReportMs = -100;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    totalRead += read;

                    long nowMs = sw.ElapsedMilliseconds;
                    if (onProgress is not null && (nowMs - lastReportMs >= 80 || (totalBytes > 0 && totalRead >= totalBytes)))
                    {
                        lastReportMs = nowMs;
                        double sec = Math.Max(0.05, sw.Elapsed.TotalSeconds);
                        double speedMBps = (totalRead / (1024.0 * 1024.0)) / sec;
                        double pct = totalBytes > 0 ? Math.Clamp(totalRead * 100.0 / totalBytes, 0, 100) : 0;
                        onProgress(new UpdateDownloadProgress(pct, totalRead, totalBytes, speedMBps));
                    }
                }
                onProgress?.Invoke(new UpdateDownloadProgress(100, totalRead, totalBytes > 0 ? totalBytes : totalRead,
                    (totalRead / (1024.0 * 1024.0)) / Math.Max(0.05, sw.Elapsed.TotalSeconds)));
            }

            // Detect ZIP ('PK') vs direct EXE ('MZ')
            byte[] header = new byte[2];
            await using (FileStream fs = File.OpenRead(downloadPath))
            {
                if (await fs.ReadAsync(header, ct).ConfigureAwait(false) < 2)
                {
                    return (false, "Downloaded file is empty.");
                }
            }

            if (header[0] == (byte)'P' && header[1] == (byte)'K')
            {
                if (File.Exists(newExePath)) File.Delete(newExePath);
                using ZipArchive zip = ZipFile.OpenRead(downloadPath);
                ZipArchiveEntry? exeEntry = zip.Entries.FirstOrDefault(e =>
                    e.Name.Equals("Hippolay.exe", StringComparison.OrdinalIgnoreCase));
                if (exeEntry is null)
                {
                    return (false, "ZIP does not contain Hippolay.exe.");
                }
                exeEntry.ExtractToFile(newExePath, overwrite: true);
            }
            else if (header[0] == (byte)'M' && header[1] == (byte)'Z')
            {
                if (IsInnoSetupInstaller(downloadPath))
                {
                    string setupExe = Path.Combine(tempDir, "Hippolay-Setup.exe");
                    File.Copy(downloadPath, setupExe, overwrite: true);
                    int curPid = Environment.ProcessId;
                    string setupCmdPath = Path.Combine(tempDir, "run_setup.cmd");
                    string pfExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Hippolay", "Hippolay.exe");
                    string launchExe = File.Exists(pfExe) ? pfExe : currentExe;
                    string logFile = Path.Combine(tempDir, "updater.log");
                    string setupScript =
                        "@echo off\r\n" +
                        $"echo [%date% %time%] Waiting for PID {curPid} > \"{logFile}\"\r\n" +
                        "set /a tries=0\r\n" +
                        ":waitloop\r\n" +
                        $"tasklist /FI \"PID eq {curPid}\" 2>NUL | find /I \"{curPid}\" >NUL\r\n" +
                        "if not errorlevel 1 (\r\n" +
                        "  set /a tries+=1\r\n" +
                        "  if %tries% GEQ 12 (\r\n" +
                        $"    taskkill /F /PID {curPid} >NUL 2>&1\r\n" +
                        "    goto runsetup\r\n" +
                        "  )\r\n" +
                        "  timeout /t 1 /nobreak >NUL\r\n" +
                        "  goto waitloop\r\n" +
                        ")\r\n" +
                        ":runsetup\r\n" +
                        $"\"{Environment.SystemDirectory}\\taskkill.exe\" /F /IM Hippolay.exe >NUL 2>&1\r\n" +
                        $"echo [%date% %time%] Running Setup >> \"{logFile}\"\r\n" +
                        $"powershell -NoProfile -WindowStyle Hidden -Command \"try {{ $p = Start-Process -FilePath '{setupExe.Replace("'", "''")}' -ArgumentList '/SILENT','/CLOSEAPPLICATIONS','/SUPPRESSMSGBOXES','/NORESTART' -Verb RunAs -Wait -PassThru; Add-Content '{logFile.Replace("'", "''")}' ('Setup Exit=' + $p.ExitCode) }} catch {{ Add-Content '{logFile.Replace("'", "''")}' ('Setup Err=' + $_) }}\"\r\n" +
                        "timeout /t 1 /nobreak >NUL\r\n" +
                        $"set \"TARGET={launchExe}\"\r\n" +
                        $"if not exist \"%TARGET%\" set \"TARGET={currentExe}\"\r\n" +
                        $"echo [%date% %time%] Launching %TARGET% >> \"{logFile}\"\r\n" +
                        $"start \"\" \"%TARGET%\"\r\n" +
                        "timeout /t 2 /nobreak >NUL\r\n" +
                        $"del /F /Q \"{tempDir}\\payload.bin\" \"{tempDir}\\Hippolay-Setup.exe\" \"{tempDir}\\Hippolay.exe\" \"{tempDir}\\apply_update.cmd\" >NUL 2>&1\r\n" +
                        "del \"%~f0\"\r\n";
                    File.WriteAllText(setupCmdPath, setupScript);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/C \"{setupCmdPath}\"",
                        WindowStyle = ProcessWindowStyle.Hidden,
                        UseShellExecute = true
                    });
                    requestAppExit();
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1200).ConfigureAwait(false);
                        Environment.Exit(0);
                    });
                    return (true, "Launching installer and restarting...");
                }
                File.Copy(downloadPath, newExePath, overwrite: true);
            }
            else
            {
                return (false, "Downloaded file is not a valid EXE or ZIP (check GitHub release asset).");
            }

            if (new FileInfo(newExePath).Length < 1024 * 1024)
            {
                return (false, "Downloaded EXE appears incomplete.");
            }

            // Write self-swapper batch script that waits for current PID to exit, replaces EXE, and relaunches
            int pid = Environment.ProcessId;
            string cmdPath = Path.Combine(tempDir, "apply_update.cmd");
            string script =
                "@echo off\r\n" +
                ":waitloop\r\n" +
                $"tasklist /FI \"PID eq {pid}\" 2>NUL | find /I \"{pid}\" >NUL\r\n" +
                "if not errorlevel 1 (\r\n" +
                "  timeout /t 1 /nobreak >NUL\r\n" +
                "  goto waitloop\r\n" +
                ")\r\n" +
                $"copy /Y \"{newExePath}\" \"{currentExe}\" >NUL\r\n" +
                $"start \"\" \"{currentExe}\"\r\n" +
                "del \"%~f0\"\r\n";

            File.WriteAllText(cmdPath, script);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/C \"{cmdPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });

            requestAppExit();
            return (true, "Updating and restarting...");
        }
        catch (Exception ex)
        {
            AppLogger.Error("UpdateService.DownloadAndLaunchSwapAsync", ex);
            return (false, $"Update failed: {ex.Message}");
        }
    }

    public static void CleanupStaleUpdateFiles()
    {
        try
        {
            Version curVer = CurrentVersion;
            int myPid = Environment.ProcessId;
            string currentDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\', '/');

            // 1. Terminate any older-version running HippoLay instances
            foreach (Process p in Process.GetProcessesByName("Hippolay"))
            {
                try
                {
                    if (p.Id == myPid) continue;
                    string? exe = p.MainModule?.FileName;
                    if (string.IsNullOrEmpty(exe)) continue;
                    var fvi = FileVersionInfo.GetVersionInfo(exe);
                    var procVer = new Version(Math.Max(0, fvi.FileMajorPart), Math.Max(0, fvi.FileMinorPart), Math.Max(0, fvi.FileBuildPart), 0);
                    if (procVer < new Version(curVer.Major, curVer.Minor, curVer.Build, 0))
                    {
                        AppLogger.Info($"Terminating out-of-date instance Hippolay v{procVer} (PID {p.Id})");
                        p.Kill(entireProcessTree: true);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }

            // 2. Delete temporary update downloads & scripts in %TEMP%\HippoLayUpdate
            string tempDir = Path.Combine(Path.GetTempPath(), "HippoLayUpdate");
            if (Directory.Exists(tempDir))
            {
                foreach (string file in Directory.GetFiles(tempDir))
                {
                    string name = Path.GetFileName(file);
                    if (name.Equals("updater.log", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalSeconds > 20 ||
                            name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                            name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                        {
                            File.Delete(file);
                        }
                    }
                    catch { }
                }
            }

            // 3. Delete any renamed-aside .old executables in current install directory
            if (Directory.Exists(currentDir))
            {
                foreach (string oldFile in Directory.GetFiles(currentDir, "*.old*"))
                {
                    try { File.Delete(oldFile); } catch { }
                }
            }

            // 4. Remove duplicate per-user install folders when not running from them
            string[] legacyDirs =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Hippolay"),
            ];
            foreach (string dir in legacyDirs)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                    string full = Path.GetFullPath(dir).TrimEnd('\\', '/');
                    if (full.Equals(currentDir, StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.Delete(full, recursive: true);
                }
                catch { }
            }
        }
        catch { }
    }
}

public sealed record PatchNoteEntry(string Version, string Date, string[] Notes);

public static class PatchNotesCatalog
{
    public static IReadOnlyList<PatchNoteEntry> Entries { get; } =
    [
        new PatchNoteEntry("v2.13.0", "2026-12-19",
        [
            "Pro Telemetry & In-Game Frame-Time Graph: added 0.1% Low FPS, live RTSS-style ms frametime graph on in-game HUD, GPU VRAM/Watts/Clock/Fan %, CPU Watts/Clock, Post-Game Match Recap banner, and 1-click Shareable Benchmark Card PNG.",
            "Sonar-Style Multi-App Audio Mixer & Universal Media: independent volume sliders for Music, Active Game, Discord, and Browser + global Microphone Mute hotkey/indicator + track detection for Spotify, YouTube Music, Apple Music, Tidal, and VLC.",
            "Gaming QOL & Crosshair Editor Pro: Auto Game-Boost (background RAM trim & launcher helper priority throttle), in-game Stopwatch/Timer, Custom Hotkey Rebinder, and Crosshair Pro (T-Shape, gap, thickness, center dot, outline, shareable HLX codes).",
            "Dashboard Layout Upgrades: 56px Mini-Bar Dock Mode, drag-and-drop / clickable Bento card reordering, and 15s low-impact SSD Free Space & Temperature widget."
        ]),
        new PatchNoteEntry("v2.12.2", "2026-12-18",
        [
            "Zero-Lock Installer & Updater Fix (Code 32): fixed PrepareToInstall to invoke {sys}\\taskkill.exe via full system path, added NTFS .old rename-aside fallback when replacing locked executables, and added fast 1.2s exit watchdog on update."
        ]),
        new PatchNoteEntry("v2.12.1", "2026-12-18",
        [
            "PresentMon-Grade FPS Accuracy Fix: switched ETW frame timing from C# buffer-arrival clock to hardware kernel QPC timestamps (eliminates 4x burst spikes and 1 FPS dropouts).",
            "DXGI/D3D9/Vulkan Filtering: pairs PresentStart->PresentStop to reject DXGI_PRESENT_TEST, WAS_STILL_DRAWING, and OCCLUDED dummy calls; filters DxgKrnl Present_V1 with 0x08000000 Present keyword and display-present bitmasks.",
            "Per-SwapChain Isolation & Strict Game PID: isolates secondary launcher/UI swapchains so they never sum onto main 3D FPS, and locks FPS strictly onto the verified game PID (never dwm.exe, explorer.exe, or browsers).",
            "True Frame-Time 1% Low: computes 1% Low FPS from worst 1% individual frame intervals (ms) and auto-resets stats on new game launch."
        ]),
        new PatchNoteEntry("v2.12.0", "2026-12-18",
        [
            "Strict Game-Only Overlay & Crosshair: blocks desktop shell classes (Progman/WorkerW/Tray), browsers (Chrome/Edge/Firefox/Opera/Brave/Arc/Zen), Wallpaper Engine, terminals, and editors; follows the active game monitor.",
            "Lightweight Performance: caches Windows GPU Engine counters (30s refresh), caches Overlay DPI, and stops animation timers when idle or when Smooth Animations is OFF.",
            "Smooth Animations Toggle: smoothly animates gauges, arcs, LED bars, update shimmer, and Spotify vinyl (when playing), toggleable under Settings -> Appearance.",
            "Audio Integration & QOL: added UI/Telemetry Audio Cues (game hook, screenshot, thermal alerts, clicks), System Master Volume & Mute pill in Audio Deck, 1-Click RAM Clean button, Ctrl+Shift+F8 Screenshot capture, and 1% Low HUD metric toggle.",
            "Visual Bug Fixes: fixed Day Mode contrast across dropdowns/switches/toggles/sliders, fixed text overlap on narrow/portrait widths, and added scrollable clipping to Settings."
        ]),
        new PatchNoteEntry("v2.11.6", "2026-12-18",
        [
            "Completed full rebrand to HippoLay across namespaces, assemblies, solution, installer, AppData, ETW session, mutex, and startup tasks."
        ]),
        new PatchNoteEntry("v2.11.5", "2026-12-18",
        [
            "Fixed Inno Setup abort/vanish at 'Preparing to Install': removed conflicting AppMutex/RestartManager locks, removed /T tree-kill from taskkill, and removed protected-folder shortcut deletions.",
            "Regenerated crisp HippoLay wizard_small.bmp top-right installer icon."
        ]),
        new PatchNoteEntry("v2.11.4", "2026-12-18",
        [
            "Fixed giant RAM readout bug (e.g. 23953010000.0 GB) caused by LHM 0.9.7 changing SensorType.Data from GiB to Bytes; now prioritizes Win32 GlobalMemoryStatusEx and normalizes units."
        ]),
        new PatchNoteEntry("v2.11.3", "2026-12-18",
        [
            "Updates now delete all out-of-date instances, duplicate install folders, stale DLLs, and temporary %TEMP%\\HippoLayUpdate installers."
        ]),
        new PatchNoteEntry("v2.11.2", "2026-12-18",
        [
            "Fixed LibreHardwareMonitor 0.9.7 startup crash on .NET 8 (ArgumentNullException in Mutexes.Open) by pinning net8-native 0.9.7-pre780 with full PawnIO AMD Ryzen & Intel support.",
            "Fixed post-update app relaunch: hardened single-instance mutex wait, verified elevated Task Scheduler launch before exiting starter process, and detached updater script with logging.",
            "Prevented redundant PawnIO re-installation when PawnIO service/driver is already present."
        ]),
        new PatchNoteEntry("v2.11.1", "2026-12-18",
        [
            "Upgraded LibreHardwareMonitorLib to 0.9.7 + bundled signed PawnIO driver in Setup so AMD Ryzen & Intel CPU temps work on Windows 11 even when WinRing0 is blocked.",
            "Added HWiNFO64 registry & WMI MSAcpi_ThermalZoneTemperature fallbacks for broader hardware compatibility.",
            "Fixed Day Mode contrast on HUD pills/card borders and fixed RAM card value/label spacing in compact layouts."
        ]),
        new PatchNoteEntry("v2.11.0", "2026-12-18",
        [
            "Overkill Hybrid Custom UI: chamfered cyber-glass cards, circular Frame-Time ring, GPU thermal arc gauge, CPU load ring, 24-segment LED load bars, and 2x supersampled sprites.",
            "Live Update Progress Bar in the title bar and Settings -> Updates (shows %, MB downloaded, and MB/s speed).",
            "Fixed Session Clock font scaling so seconds never clip in narrow bottom cards."
        ]),
        new PatchNoteEntry("v2.10.6", "2026-12-18",
        [
            "Added an in-app Uninstall HippoLay button under Settings -> Updates & System (launches unins000.exe cleanly or opens Windows Apps)."
        ]),
        new PatchNoteEntry("v2.10.5", "2026-12-18",
        [
            "Fixed infinite self-update loop where non-elevated updater batch could not launch the elevated Setup installer (now uses UAC-elevated Start-Process -Verb RunAs -Wait)."
        ]),
        new PatchNoteEntry("v2.10.4", "2026-12-18",
        [
            "Broadened motherboard SuperIO/CPU temperature fallbacks (Tctl, Tdie, Core, Socket, VRM) and added one-time CPU sensor diagnostics to hippolay.log.",
            "Added Safe Mode status/action on CPU card when temps are disabled and cleaned Update Source label in Settings."
        ]),
        new PatchNoteEntry("v2.10.3", "2026-12-18",
        [
            "Fixed GitHub Release .exe download bug where /releases/download/ URLs were rewritten to API JSON."
        ]),
        new PatchNoteEntry("v2.10.2", "2026-12-18",
        [
            "Locked auto-updater strictly to GitHub (github.com / api.github.com / githubusercontent.com) and blocked all non-GitHub update sources."
        ]),
        new PatchNoteEntry("v2.10.1", "2026-12-18",
        [
            "Dashboard GPU and CPU cards now display detected hardware model names (e.g. RX 6900 XT, Ryzen / Core CPU) via LibreHardwareMonitor & Windows Registry.",
            "Increased portrait RAM card height (98px) so usage value never touches USED bar."
        ]),
        new PatchNoteEntry("v2.10.0", "2026-12-18",
        [
            "Migrated remote auto-updater from Google Drive to GitHub Releases (supports 'owner/repo' or release URL).",
            "Added full GitHub repository documentation (README.md, .gitignore, and GitHub Actions release workflow)."
        ]),
        new PatchNoteEntry("v2.9.9", "2026-12-18",
        [
            "Fixed AMD Radeon RX 6900 XT (and other AMD dGPUs) being mislabeled as Integrated GPU when Nvidia SMI is absent.",
            "Enabled user-mode GPU/ADL/NVML sensors even in Safe Anti-Cheat Mode.",
            "Allowed ETW FPS monitor to start via Performance Log Users group without full Admin elevation."
        ]),
        new PatchNoteEntry("v2.9.8", "2026-12-18",
        [
            "Fixed Google Drive 70MB update download timeout (increased HttpClient timeout from 25s to 5m).",
            "Added update failure popup and error logging to hippolay.log."
        ]),
        new PatchNoteEntry("v2.9.7", "2026-12-18",
        [
            "Hardened installer against 'code 32' file lock: kills Hippolay.exe process tree and waits up to 4.5s for file handle release before extracting."
        ]),
        new PatchNoteEntry("v2.9.6", "2026-12-18",
        [
            "Fixed Desktop CPU Temps: Installer registers one-time UAC-free elevated task (HippoLayElevated) for WinRing0/MSR CPU sensors + multi-zone ACPI fallback.",
            "Added 1-click 'Enable Temps' button on CPU card when running without elevation."
        ]),
        new PatchNoteEntry("v2.9.5", "2026-12-17",
        [
            "Added detailed Settings: Temp Unit (C/F), FPS Sparkline Target (60/144/240), Overlay Edge Margin (6/12/24px), Text Outline toggle, and Thermal Alert Threshold (75/85/92C).",
            "Updated local installation cleanly to v2.9.5."
        ]),
        new PatchNoteEntry("v2.9.4", "2026-12-17",
        [
            "Upgraded Installer with custom HippoLay telemetry sidebar artwork and 'What HippoLay Offers' feature showcase page.",
            "Added Dark Mode / Day Mode toggle in Theme settings and top window bar.",
            "Reorganized Settings into matching categories: Theme, Dashboard, In-Game HUD, Game & Perf, and Updates."
        ]),
        new PatchNoteEntry("v2.9.3", "2026-12-17",
        [
            "Fixed 'DeleteFile failed; code 32' during in-app updates: updater now waits for HippoLay to exit before launching Setup, and Setup kills any lingering process before extracting."
        ]),
        new PatchNoteEntry("v2.9.2", "2026-12-17",
        [
            "Added rotating error & issue log (%APPDATA%\\HippoLay\\hippolay.log) + 'View Error Log' button in Updates.",
            "Removed startup Admin prompt dialog so HippoLay launches immediately without nagging."
        ]),
        new PatchNoteEntry("v2.9.1", "2026-12-17",
        [
            "Fixed 'Parameter is not valid' GDI+ crash on resize/minimize by guarding CreateRoundedRect, card shells, and OnPaint."
        ]),
        new PatchNoteEntry("v2.9.0", "2026-12-17",
        [
            "Reorganized Settings tabs into Theme, Dashboard, In-Game HUD, Features, & Updates.",
            "Moved Always-On-Top & Auto-Minimize on Game Launch into Theme; Crosshair & Integrations into Features."
        ]),
        new PatchNoteEntry("v2.8.9", "2026-12-17",
        [
            "Fixed Network Upload (Mbps) clipping at the bottom of the Network widget.",
            "Added toggleable Custom Center Crosshair overlay (Dot, Cross, Ring, Chevron) with S/M/L size & color picker."
        ]),
        new PatchNoteEntry("v2.8.8", "2026-12-17",
        [
            "Removed per-launch Admin UAC prompt (app now opens asInvoker; ETW permissions granted once during install).",
            "App always opens first before checking for updates, then shows a 'Yes, Install' / 'Later' popup."
        ]),
        new PatchNoteEntry("v2.8.7", "2026-12-17",
        [
            "Fixed portrait/small-window card collisions (FPS stats vs HUD pill, GPU/RAM subtitle vs progress bar).",
            "Added Integrations Settings tab with individual ON/OFF toggles:",
            "  Per-Game Overlay Profiles, Auto High-Performance Power Plan, Thermal Alerts (>85C), Match Benchmark CSV Logger, & Discord Rich Presence."
        ]),
        new PatchNoteEntry("v2.8.6", "2026-12-17",
        [
            "Auto-measured metric pills & wider Font/Opacity/RAM tabs so labels never clip.",
            "Scaled Settings row heights (Px(50)) and ellipsis clipping to prevent overlapping subtitles.",
            "Fixed Spotify 'Pick Song' button width and Active Target text height so tall names never cut off."
        ]),
        new PatchNoteEntry("v2.8.5", "2026-12-17",
        [
            "Fixed all encoding/mojibake characters and replaced window buttons with crisp vector icons.",
            "Renamed Studio to Dashboard, removed Minimal view, and added Dashboard card customization in Settings (FPS/GPU/CPU/RAM + widgets).",
            "Removed Corner & Layout dropdowns; interactive 16:9 Overlay Preview now controls corner + live Backdrop Pill & S/M/L sizing.",
            "FPS & Temps are now default In-Game metrics, with optional toggles for RAM, Frame Time (ms), Network (Net), and Clock."
        ]),
        new PatchNoteEntry("v2.8.4", "2026-12-17",
        [
            "Auto-Update now always asks before downloading/installing (with skip-for-session on No).",
            "Removed top-bar Screen Selection option for a cleaner title bar.",
            "Added interactive 16:9 In-Game HUD corner preview (click any corner to move overlay) + Arial font & Opacity tabs.",
            "Added QoL tools: 1-click Copy Telemetry, Reset Session Stats, Auto-Minimize on Game Launch, and Hotkey Cheatsheet."
        ]),
        new PatchNoteEntry("v2.8.3", "2026-12-17",
        [
            "Switched Dashboard UI to crisp Arial fonts with ClearType subpixel rendering.",
            "Larger default window (1240x760) with full proportional text scaling on resize.",
            "Added lightweight 30fps auto-idle gauge animations (0% CPU when settled/minimized)."
        ]),
        new PatchNoteEntry("v2.8.2", "2026-12-17",
        [
            "Single-file Google Drive installer (Hippolay-Setup-v2.8.2.exe) with version in filename.",
            "Remote Auto-Update now reads version directly from the Drive file and runs silent installer updates.",
            "Added in-app Patch Notes viewer and automatic post-update What's New popup."
        ]),
        new PatchNoteEntry("v2.8.1", "2026-12-17",
        [
            "Fixed '<' JSON parse error in Remote Auto-Update Check.",
            "Added Installed and Available version numbers in top bar and Settings."
        ]),
        new PatchNoteEntry("v2.8.0", "2026-12-17",
        [
            "Redesigned custom Bento, Minimal, and GT Cockpit dashboard UI with custom vector icons.",
            "Added Inno Setup Windows installer (Hippolay-Setup) and Safe Anti-Cheat mode."
        ])
    ];
}

public static class AppLogger
{
    private static readonly object Gate = new();

    public static string LogFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "HippoLay",
        "hippolay.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string context, Exception ex) => Write("ERROR", $"{context}: {ex.GetType().Name} - {ex.Message}\r\n{ex.StackTrace}");
    public static void Error(string context, string message) => Write("ERROR", $"{context}: {message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                string? dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 512 * 1024)
                {
                    File.WriteAllText(LogFilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [INFO] Log rotated\r\n");
                }

                File.AppendAllText(LogFilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}\r\n");
            }
        }
        catch
        {
            // Never throw from logger
        }
    }
}
