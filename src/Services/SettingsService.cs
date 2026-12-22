using System.Diagnostics;
using System.Security.Cryptography;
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

    private static readonly object SettingsGate = new();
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
        lock (SettingsGate)
        {
            foreach (string path in new[] { _settingsPath, _settingsPath + ".bak" })
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    var loaded = JsonSerializer.Deserialize<OverlaySettings>(File.ReadAllText(path), SerializerOptions);
                    if (loaded is null) continue;

                    if (string.IsNullOrWhiteSpace(loaded.UpdateManifestUrl) ||
                        !UpdateService.IsAllowedGitHubSource(loaded.UpdateManifestUrl))
                        loaded.UpdateManifestUrl = "ContentHippo/HippoLay";

                    if (path != _settingsPath)
                        AppLogger.Info("Recovered settings from last-known-good backup.");
                    return loaded;
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SettingsService.Load", ex);
                }
            }

            return new OverlaySettings();
        }
    }

    public void Save(OverlaySettings settings)
    {
        lock (SettingsGate)
        {
            string tempPath = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
                File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, SerializerOptions));

                if (!File.Exists(_settingsPath))
                {
                    File.Move(tempPath, _settingsPath);
                    return;
                }

                // Preserve the previous valid configuration. If the primary was corrupt,
                // leave the existing last-known-good backup intact.
                bool previousValid = false;
                try
                {
                    previousValid = JsonSerializer.Deserialize<OverlaySettings>(
                        File.ReadAllText(_settingsPath), SerializerOptions) is not null;
                }
                catch (JsonException) { }

                File.Replace(tempPath, _settingsPath, previousValid ? _settingsPath + ".bak" : null);
            }
            catch (Exception ex)
            {
                AppLogger.Error("SettingsService.Save", ex);
            }
            finally
            {
                try { File.Delete(tempPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}

public sealed record UpdateCheckResult(bool UpdateAvailable, Version? LatestVersion, string? DownloadUrl, string StatusMessage, string? Sha256 = null);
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


    private static Version NormalizeVersion(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    internal static bool TryGetInstallerVersion(string url, out Version? version)
    {
        version = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return false;

        string[] segments = uri.AbsolutePath.Trim('/').Split('/');
        if (segments.Length != 6 ||
            !segments[2].Equals("releases", StringComparison.OrdinalIgnoreCase) ||
            !segments[3].Equals("download", StringComparison.OrdinalIgnoreCase)) return false;

        Match name = Regex.Match(Uri.UnescapeDataString(segments[5]),
            @"^Hippolay-Setup-v?(\d+\.\d+\.\d+(?:\.\d+)?)\.exe$", RegexOptions.IgnoreCase);
        if (!name.Success || !Version.TryParse(name.Groups[1].Value, out Version? parsed) ||
            !Version.TryParse(Uri.UnescapeDataString(segments[4]).TrimStart('v','V'), out Version? tag) ||
            NormalizeVersion(parsed) != NormalizeVersion(tag)) return false;
        version = NormalizeVersion(parsed);
        return true;
    }

    private static bool IsTrustedResponse(HttpResponseMessage response)
    {
        Uri? uri = response.RequestMessage?.RequestUri;
        return uri is not null && uri.Scheme == Uri.UriSchemeHttps &&
            (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(string manifestInput, CancellationToken ct = default)
    {
        string url = NormalizeDownloadUrl(manifestInput);
        Version current = NormalizeVersion(CurrentVersion);
        string curStr = current.ToString(3);
        if (string.IsNullOrEmpty(url))
            return new(false, null, null, "Set a GitHub repository (owner/repo) or release installer URL.");

        // Explicit installer URLs are versioned; never invent v99 or treat an arbitrary EXE as an update.
        if (TryGetInstallerVersion(url, out Version? direct) && direct is not null)
            return direct > current
                ? new(true, direct, url, $"Installed: v{curStr} | Available: v{direct.ToString(3)}")
                : new(false, direct, null, $"Installed: v{curStr} | Selected version is not newer.");

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd($"HippoLay-Updater/{curStr}");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            using var resp = await Http.SendAsync(req, deadline.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode || !IsTrustedResponse(resp))
                return new(false, null, null, $"Update check failed (HTTP {(int)resp.StatusCode}).");

            using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false));
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True ||
                root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
                return new(false, null, null, "This release is not a stable update.");
            string? ver = root.TryGetProperty("tag_name", out var tag) ? tag.GetString()?.TrimStart('v','V') : null;
            if (!Version.TryParse(ver, out Version? parsed))
                return new(false, null, null, "Invalid GitHub release version.");
            Version latest = NormalizeVersion(parsed);
            if (latest <= current)
                return new(false, latest, null, $"Installed: v{curStr} | Latest: v{latest.ToString(3)} (Up to date)");
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assets.EnumerateArray())
                {
                    string? download = asset.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                    if (download is null || !TryGetInstallerVersion(download, out var assetVersion) || assetVersion != latest)
                        continue;
                    string? digest = asset.TryGetProperty("digest", out var hash) && hash.ValueKind == JsonValueKind.String
                        ? hash.GetString() : null;
                    string? sha256 = digest is not null && Regex.IsMatch(digest, @"^sha256:[0-9a-fA-F]{64}$")
                        ? digest.Substring(7) : null;
                    return new(true, latest, download, $"Installed: v{curStr} | Available: v{latest.ToString(3)}", sha256);
                }
            }
            return new(false, latest, null, $"v{latest.ToString(3)} has no matching Windows installer. Try the release page.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("UpdateService.CheckForUpdateAsync", ex);
            return new(false, null, null, $"Update check error: {ex.Message}");
        }
    }

    public static string InstallerLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HippoLay", "installer.log");
    public static string UpdateLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HippoLay", "updater.log");

    // A fresh staging folder for each attempt avoids overwriting a previously running setup.
    private static string StageRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HippoLay", "Updates");

    private static int _downloadInProgress;

    public static async Task<(bool Success, string Message)> DownloadAndLaunchSwapAsync(
        string downloadUrl, Action requestAppExit,
        Action<UpdateDownloadProgress>? onProgress = null,
        CancellationToken ct = default, string? expectedSha256 = null)
    {
        if (Interlocked.CompareExchange(ref _downloadInProgress, 1, 0) != 0)
            return (false, "An update download is already in progress.");
        try
        {
            if (!TryGetInstallerVersion(downloadUrl, out Version? version) || version is null ||
                version <= NormalizeVersion(CurrentVersion))
                return (false, "A newer, version-matched HippoLay GitHub installer is required.");

            string stage = Path.Combine(StageRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            string setupPath = Path.Combine(stage, $"Hippolay-Setup-{version.ToString(3)}.exe");
            string partialPath = setupPath + ".partial";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            CancellationToken token = timeout.Token;

            using var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            req.Headers.UserAgent.ParseAdd("HippoLay-Updater/" + CurrentVersion.ToString(3));
            using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode || !IsTrustedResponse(resp))
                    return (false, $"Installer download failed (HTTP {(int)resp.StatusCode}).");
                long length = resp.Content.Headers.ContentLength ?? -1;
                const long maxSize = 512L * 1024 * 1024;
                if (length > maxSize) return (false, "Installer exceeds the supported size.");
                await using Stream src = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using FileStream dst = File.Create(partialPath);
                byte[] buffer = new byte[65536];
                long received = 0, lastReport = -100;
                var sw = Stopwatch.StartNew();
                int count;
                while ((count = await src.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    received += count;
                    if (received > maxSize) return (false, "Installer exceeds the supported size.");
                    await dst.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    if (sw.ElapsedMilliseconds - lastReport >= 100)
                    {
                        lastReport = sw.ElapsedMilliseconds;
                        double pct = length > 0 ? Math.Clamp(100.0 * received / length, 0, 99.9) : 0;
                        onProgress?.Invoke(new(pct, received, length, received / 1048576.0 / Math.Max(.05, sw.Elapsed.TotalSeconds)));
                    }
                }
                if (received < 1024 * 1024 || (length >= 0 && received != length))
                    return (false, "Installer download is incomplete. Please retry.");
                onProgress?.Invoke(new(100, received, length > 0 ? length : received,
                    received / 1048576.0 / Math.Max(.05, sw.Elapsed.TotalSeconds)));
            } // Dispose download stream and file handle BEFORE launching anything.

            await using (var file = File.OpenRead(partialPath))
            {
                byte[] header = new byte[2];
                await file.ReadExactlyAsync(header, token).ConfigureAwait(false);
                if (header[0] != 'M' || header[1] != 'Z')
                    return (false, "The release asset is not a Windows executable.");
                if (expectedSha256 is not null)
                {
                    file.Position = 0;
                    string hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
                    if (!hash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                        return (false, "Installer SHA-256 verification failed.");
                }
                else AppLogger.Info("Update asset has no GitHub SHA-256 digest; verified size and executable header only.");
            }
            File.Move(partialPath, setupPath);

            string currentExe = Environment.ProcessPath ?? Application.ExecutablePath;
            // PowerShell receives an encoded, literal script; no CMD percent expansion or quote ambiguity.
            // Wait for this exact process to exit normally, never globally kill all HippoLay processes.
            // Inno Setup owns replacement and rollback; never copy an installer over the running app.
            string Q(string value) => "'" + value.Replace("'", "''") + "'";
            string script = $$"""
                $ErrorActionPreference = 'Stop'
                $setup = {{Q(setupPath)}}
                $target = {{Q(currentExe)}}
                $log = {{Q(UpdateLogPath)}}
                $installLog = {{Q(InstallerLogPath)}}
                function Note($m) { Add-Content -LiteralPath $log -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $m) }
                try {
                    Note 'Waiting for HippoLay to exit.'
                    $old = Get-Process -Id {{Environment.ProcessId}} -ErrorAction SilentlyContinue
                    if ($null -ne $old -and -not $old.WaitForExit(45000)) { throw 'HippoLay did not close within 45 seconds. Exit from the tray and retry.' }
                    if (Test-Path -LiteralPath $target) {
                        $locked = $true
                        for ($i=0; $i -lt 30; $i++) {
                            try {
                                $f = [IO.File]::Open($target, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
                                $f.Dispose(); $locked = $false; break
                            } catch [IO.IOException] { Start-Sleep -Milliseconds 500 }
                        }
                        if ($locked) { throw 'HippoLay executable remains locked (Windows error 32). Close other HippoLay instances and retry.' }
                    }
                    Note 'Starting installer after executable lock released.'
                    $argsList = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CLOSEAPPLICATIONS',('/LOG="' + $installLog + '"'))
                    $installer = Start-Process -FilePath $setup -ArgumentList $argsList -Verb RunAs -Wait -PassThru
                    Note ('Installer exit code: ' + $installer.ExitCode)
                    if ($installer.ExitCode -ne 0) { throw ('Installer failed with exit code ' + $installer.ExitCode + '. See ' + $installLog) }
                    $installed = Join-Path $env:ProgramFiles 'Hippolay\Hippolay.exe'
                    $launch = if (Test-Path -LiteralPath $installed) { $installed } else { $target }
                    if (-not (Test-Path -LiteralPath $launch)) { throw 'Installation completed but executable was not found.' }
                    $actual = [Diagnostics.FileVersionInfo]::GetVersionInfo($launch)
                    if (($actual.FileMajorPart -ne {{version.Major}}) -or ($actual.FileMinorPart -ne {{version.Minor}}) -or
                        ($actual.FileBuildPart -ne {{version.Build}})) { throw 'Installed executable version did not match the release.' }
                    Note ('Launching verified version ' + $actual.FileVersion)
                    Start-Process -FilePath $launch
                } catch {
                    Note ('ERROR: ' + $_.Exception.Message)
                    Add-Type -AssemblyName System.Windows.Forms
                    [void][System.Windows.Forms.MessageBox]::Show(($_.Exception.Message + "`n`nLog: " + $log), 'HippoLay Update Error')
                    if ((Test-Path -LiteralPath $target) -and -not (Get-Process -Name Hippolay -ErrorAction SilentlyContinue)) {
                        Start-Process -FilePath $target
                    }
                }
                """;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false, CreateNoWindow = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-EncodedCommand");
            psi.ArgumentList.Add(encoded);
            using var helper = Process.Start(psi);
            if (helper is null) return (false, "Could not start the installer helper.");
            AppLogger.Info($"Update v{version.ToString(3)} downloaded; waiting for graceful installer handoff.");
            requestAppExit();
            return (true, "Closing HippoLay to install the update...");
        }
        catch (Exception ex)
        {
            AppLogger.Error("UpdateService.DownloadAndLaunchSwapAsync", ex);
            return (false, $"Update failed: {ex.Message}");
        }
        finally { Interlocked.Exchange(ref _downloadInProgress, 0); }
    }

    public static void CleanupStaleUpdateFiles()
    {
        // Do not kill applications, remove install directories or delete current update payloads.
        // Only our own uniquely named staging directories older than 14 days are eligible.
        try
        {
            if (!Directory.Exists(StageRoot)) return;
            foreach (string folder in Directory.EnumerateDirectories(StageRoot))
            {
                if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out _) ||
                    DateTime.UtcNow - Directory.GetLastWriteTimeUtc(folder) < TimeSpan.FromDays(14) ||
                    (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) { AppLogger.Error("UpdateService.Cleanup", ex); }
    }

}

public sealed record PatchNoteEntry(string Version, string Date, string[] Notes);

public static class PatchNotesCatalog
{
    public static IReadOnlyList<PatchNoteEntry> Entries { get; } =
    [
        new PatchNoteEntry("v2.19.1", "2026-12-22",
        [
            "Dashboard: show or hide Music, Active Target and Clock from the top of Dashboard settings.",
            "Appearance: match the current Windows wallpaper accent.",
            "Navigation: improved text scaling."
        ]),
        new PatchNoteEntry("v2.19.0", "2026-12-22",
        [
            "Welcome: a skippable first-run guide helps you get started.",
            "Dashboard: added PC Activity, info icons and refreshed styling.",
            "Overlay: game detection excludes WhatsApp and other messaging apps.",
            "Updates: cleaner release history and installer welcome."
        ]),
        new PatchNoteEntry("v2.18.1", "2026-12-22",
        [
            "Settings: hover explanations and a cleaner layout.",
            "Updates: removed duplicate download progress."
        ]),
        new PatchNoteEntry("v2.18.0", "2026-12-22",
        [
            "Settings: improved scaling and added keyboard navigation."
        ]),
        new PatchNoteEntry("v2.17.0", "2026-12-22",
        [
            "HippHair: settings are visible only when enabled.",
            "HUD designer: use arrow keys for precise positioning."
        ]),
        new PatchNoteEntry("v2.16.0", "2026-12-22",
        [
            "HUD designer: move and resize individual widgets, snap alignment and share layouts."
        ]),
        new PatchNoteEntry("v2.15.0", "2026-12-21",
        [
            "Place HUD on screen: capture a temporary image of any display, drag the actual HUD, enter exact X/Y coordinates, or nudge with arrow keys. Saved positions respect ultrawide safe areas and per-game profiles.",
            "Responsive text: game names, telemetry labels and values, track names, and settings fit the available card or window dimensions instead of being clipped or shortened."
        ]),
        new PatchNoteEntry("v2.14.0", "2026-12-21",
        [
            "Telemetry accuracy: frame-time lows now require real individual-frame measurements and sufficient sample counts.",
            "Stability: last-known-good settings recovery, atomic configuration saves, and corrected media polling after session reset.",
            "Dashboard: Segoe UI typography, adaptive toolbar, new Recon / Olive palette, responsive ultrawide layout and HUD safe area.",
            "Updates: uniquely staged installer, download integrity checks, graceful shutdown and lock checks to prevent Windows error 32."
        ]),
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
