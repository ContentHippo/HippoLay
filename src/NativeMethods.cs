using System.Runtime.InteropServices;

namespace HippoLay;

internal static class NativeMethods
{
    // Extended window styles
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    // Window messages
    public const int WM_NCCALCSIZE = 0x0083;
    public const int WM_NCHITTEST = 0x0084;
    public const int WM_NCLBUTTONDOWN = 0x00A1;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int WM_HOTKEY = 0x0312;

    // Hit-test / activation return codes
    public const int HTTRANSPARENT = -1;
    public const int HTCLIENT = 1;
    public const int HTCAPTION = 2;
    public const int HTLEFT = 10;
    public const int HTRIGHT = 11;
    public const int HTTOP = 12;
    public const int HTTOPLEFT = 13;
    public const int HTTOPRIGHT = 14;
    public const int HTBOTTOM = 15;
    public const int HTBOTTOMLEFT = 16;
    public const int HTBOTTOMRIGHT = 17;
    public const int MA_NOACTIVATE = 3;

    // Window styles for native Aero Snap & resize on borderless form
    public const int WS_THICKFRAME = 0x00040000;
    public const int WS_MINIMIZEBOX = 0x00020000;
    public const int WS_MAXIMIZEBOX = 0x00010000;

    // SetWindowPos constants
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    // Layered window alpha blending constants
    public const byte AC_SRC_OVER = 0x00;
    public const byte AC_SRC_ALPHA = 0x01;
    public const int ULW_ALPHA = 0x02;

    // Hotkey modifier flags
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_NOREPEAT = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;

        public Point(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Size
    {
        public int Width;
        public int Height;

        public Size(int width, int height)
        {
            Width = width;
            Height = height;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        ref Point pptDst,
        ref Size psize,
        IntPtr hdcSrc,
        ref Point pptSrc,
        int crKey,
        ref BlendFunction pblend,
        int dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    // Process access flags
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint PROCESS_QUERY_INFORMATION = 0x0400;
    public const uint PROCESS_SET_QUOTA = 0x0100;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageName(
        IntPtr hProcess,
        int dwFlags,
        System.Text.StringBuilder lpExeName,
        ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSystemTimes(out long lpIdleTime, out long lpKernelTime, out long lpUserTime);

    // Media virtual key codes
    public const byte VK_MEDIA_NEXT_TRACK = 0xB0;
    public const byte VK_MEDIA_PREV_TRACK = 0xB1;
    public const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    public const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    public static readonly IntPtr HWND_BROADCAST = new(0xffff);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    public const int SW_RESTORE = 9;
    public const int SW_SHOW = 5;

    [DllImport("user32.dll")]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyRoundedWindowCorners(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int preference = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch
        {
            // Ignore on Windows 10 or older builds
        }
    }
}

/// <summary>
/// Controls ONLY Spotify.exe's Windows Core Audio session volume &amp; mute
/// without affecting Master, Game, or Discord volume.
/// </summary>
internal static class SpotifyAudioMixer
{
    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid IidIAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public static bool TryGetMasterVolume(out float volume01, out bool isMuted)
    {
        float vol = 1f;
        bool muted = false;
        try
        {
            bool ok = WithEndpointVolume(ep =>
            {
                if (ep.GetMasterVolumeLevelScalar(out float v) == 0 && ep.GetMute(out bool m) == 0)
                {
                    vol = v;
                    muted = m;
                    return true;
                }
                return false;
            });
            volume01 = vol;
            isMuted = muted;
            return ok;
        }
        catch
        {
            volume01 = 1f;
            isMuted = false;
            return false;
        }
    }

    public static bool SetMasterVolume(float volume01)
    {
        try
        {
            Guid ctx = Guid.Empty;
            float v = Math.Clamp(volume01, 0f, 1f);
            return WithEndpointVolume(ep => ep.SetMasterVolumeLevelScalar(v, ref ctx) == 0);
        }
        catch { return false; }
    }

    public static bool ToggleMasterMute()
    {
        if (!TryGetMasterVolume(out _, out bool muted)) return false;
        try
        {
            Guid ctx = Guid.Empty;
            return WithEndpointVolume(ep => ep.SetMute(!muted, ref ctx) == 0);
        }
        catch { return false; }
    }

    public static bool TryGetMicState(out float volume01, out bool isMuted)
    {
        float vol = 1f;
        bool muted = false;
        try
        {
            bool ok = WithCaptureEndpointVolume(2 /* eCommunications */, ep =>
            {
                if (ep.GetMasterVolumeLevelScalar(out float v) == 0 && ep.GetMute(out bool m) == 0)
                {
                    vol = v;
                    muted = m;
                    return true;
                }
                return false;
            });
            if (!ok)
            {
                ok = WithCaptureEndpointVolume(0 /* eConsole */, ep =>
                {
                    if (ep.GetMasterVolumeLevelScalar(out float v) == 0 && ep.GetMute(out bool m) == 0)
                    {
                        vol = v;
                        muted = m;
                        return true;
                    }
                    return false;
                });
            }
            volume01 = vol;
            isMuted = muted;
            return ok;
        }
        catch
        {
            volume01 = 1f;
            isMuted = false;
            return false;
        }
    }

    public static bool ToggleMicMute(out bool nowMuted)
    {
        nowMuted = false;
        if (!TryGetMicState(out _, out bool currentlyMuted)) return false;
        bool targetMute = !currentlyMuted;
        nowMuted = targetMute;
        try
        {
            Guid ctx = Guid.Empty;
            bool ok1 = WithCaptureEndpointVolume(0 /* eConsole */, ep => ep.SetMute(targetMute, ref ctx) == 0);
            bool ok2 = WithCaptureEndpointVolume(2 /* eCommunications */, ep => ep.SetMute(targetMute, ref ctx) == 0);
            return ok1 || ok2;
        }
        catch { return false; }
    }

    private static bool WithCaptureEndpointVolume(int role, Func<IAudioEndpointVolume, bool> fn)
    {
        Type? enumType = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
        if (enumType is null) return false;
        object? enumObj = Activator.CreateInstance(enumType);
        if (enumObj is not IMMDeviceEnumerator enumerator) return false;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(1 /* eCapture */, role, out IMMDevice device) != 0 || device is null) return false;
            try
            {
                Guid iid = IidIAudioEndpointVolume;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out object epObj) != 0 || epObj is not IAudioEndpointVolume ep) return false;
                try { return fn(ep); }
                finally { Marshal.ReleaseComObject(ep); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private static readonly string[] MusicApps = ["Spotify", "TIDAL", "AppleMusic", "MusicBee", "foobar2000", "vlc", "mpc-hc64"];
    private static readonly string[] DiscordApps = ["Discord", "DiscordPTB", "DiscordCanary"];
    private static readonly string[] BrowserApps = ["chrome", "msedge", "firefox", "brave", "opera", "vivaldi"];

    public static bool TryGetChannelVolume(Models.AudioMixerChannel channel, string? activeGameExe, out float volume01, out bool isMuted)
    {
        volume01 = 1f;
        isMuted = false;
        HashSet<uint> pids = GetChannelPids(channel, activeGameExe);
        if (pids.Count == 0) return false;

        bool found = false;
        float foundVol = 1f;
        bool foundMute = false;
        ForEachSessionVolume(pids, includeCommEndpoint: channel == Models.AudioMixerChannel.Discord, vol =>
        {
            if (vol.GetMasterVolume(out float v) == 0 && vol.GetMute(out bool m) == 0)
            {
                foundVol = v;
                foundMute = m;
                found = true;
            }
        });
        volume01 = foundVol;
        isMuted = foundMute;
        return found;
    }

    public static bool SetChannelVolume(Models.AudioMixerChannel channel, string? activeGameExe, float volume01)
    {
        HashSet<uint> pids = GetChannelPids(channel, activeGameExe);
        if (pids.Count == 0) return false;
        float clamped = Math.Clamp(volume01, 0f, 1f);
        bool anySet = false;
        Guid ctx = Guid.Empty;
        ForEachSessionVolume(pids, includeCommEndpoint: channel == Models.AudioMixerChannel.Discord, vol =>
        {
            if (vol.SetMasterVolume(clamped, ref ctx) == 0) anySet = true;
        });
        return anySet;
    }

    public static bool ToggleChannelMute(Models.AudioMixerChannel channel, string? activeGameExe)
    {
        if (!TryGetChannelVolume(channel, activeGameExe, out _, out bool muted)) return false;
        HashSet<uint> pids = GetChannelPids(channel, activeGameExe);
        if (pids.Count == 0) return false;
        bool anySet = false;
        Guid ctx = Guid.Empty;
        ForEachSessionVolume(pids, includeCommEndpoint: channel == Models.AudioMixerChannel.Discord, vol =>
        {
            if (vol.SetMute(!muted, ref ctx) == 0) anySet = true;
        });
        return anySet;
    }

    public static (string SourceLabel, string TrackTitle, bool IsPlaying) QueryActiveMediaTrack()
    {
        // 1. Dedicated desktop music/media players
        (string Exe, string Label, string[] IdleTitles, string? StripSuffix)[] players =
        [
            ("Spotify", "SPOTIFY", ["Spotify", "Spotify Free", "Spotify Premium"], null),
            ("AppleMusic", "APPLE MUSIC", ["Apple Music"], null),
            ("TIDAL", "TIDAL", ["TIDAL"], null),
            ("MusicBee", "MUSICBEE", ["MusicBee"], " - MusicBee"),
            ("foobar2000", "FOOBAR2000", ["foobar2000"], null),
            ("vlc", "VLC MEDIA", ["VLC media player"], " - VLC media player"),
            ("mpc-hc64", "MPC-HC", ["Media Player Classic"], null)
        ];

        string? fallbackSource = null;
        foreach (var pl in players)
        {
            foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName(pl.Exe))
            {
                try
                {
                    string title = p.MainWindowTitle?.Trim() ?? string.Empty;
                    if (title.Length == 0) continue;
                    fallbackSource ??= pl.Label;

                    bool isIdle = false;
                    foreach (string idle in pl.IdleTitles)
                    {
                        if (title.Equals(idle, StringComparison.OrdinalIgnoreCase)) { isIdle = true; break; }
                    }
                    if (isIdle) continue;

                    if (pl.StripSuffix is not null && title.EndsWith(pl.StripSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        title = title[..^pl.StripSuffix.Length].Trim();
                    }
                    if (title.Length > 0)
                    {
                        return (pl.Label, title, true);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        // 2. Web media players inside active browser windows (YouTube Music, SoundCloud, Spotify Web)
        (string Marker, string Label)[] webMarkers =
        [
            (" - YouTube Music", "YOUTUBE MUSIC"),
            (" - YouTube", "YOUTUBE"),
            (" | Spotify", "SPOTIFY WEB"),
            (" - SoundCloud", "SOUNDCLOUD")
        ];

        foreach (string br in BrowserApps)
        {
            foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName(br))
            {
                try
                {
                    string title = p.MainWindowTitle?.Trim() ?? string.Empty;
                    if (title.Length == 0) continue;
                    foreach (var wm in webMarkers)
                    {
                        int idx = title.IndexOf(wm.Marker, StringComparison.OrdinalIgnoreCase);
                        if (idx > 0)
                        {
                            string clean = title[..idx].Trim();
                            if (clean.Length > 0) return (wm.Label, clean, true);
                        }
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        return fallbackSource is not null
            ? (fallbackSource, "Paused", false)
            : ("MEDIA DECK", "Play Spotify, YT Music, Apple Music, or VLC", false);
    }

    private static HashSet<uint> GetChannelPids(Models.AudioMixerChannel channel, string? activeGameExe)
    {
        var pids = new HashSet<uint>();
        if (channel == Models.AudioMixerChannel.Game)
        {
            if (string.IsNullOrWhiteSpace(activeGameExe)) return pids;
            string baseName = Path.GetFileNameWithoutExtension(activeGameExe);
            if (string.IsNullOrWhiteSpace(baseName)) return pids;
            AddPidsByName(pids, baseName);
            return pids;
        }

        string[] targets = channel switch
        {
            Models.AudioMixerChannel.Discord => DiscordApps,
            Models.AudioMixerChannel.Browser => BrowserApps,
            _ => MusicApps
        };
        foreach (string name in targets) AddPidsByName(pids, name);
        return pids;
    }

    private static void AddPidsByName(HashSet<uint> pids, string processBaseName)
    {
        try
        {
            foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName(processBaseName))
            {
                try { pids.Add((uint)p.Id); }
                finally { p.Dispose(); }
            }
        }
        catch { }
    }

    private static void ForEachSessionVolume(HashSet<uint> targetPids, bool includeCommEndpoint, Action<ISimpleAudioVolume> action)
    {
        ForEachSpotifyVolumeOnRole(targetPids, 1 /* eMultimedia */, action);
        if (includeCommEndpoint)
        {
            ForEachSpotifyVolumeOnRole(targetPids, 2 /* eCommunications */, action);
        }
    }

    private static void ForEachSpotifyVolumeOnRole(HashSet<uint> targetPids, int role, Action<ISimpleAudioVolume> action)
    {
        Type? enumType = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
        if (enumType is null) return;
        object? enumObj = Activator.CreateInstance(enumType);
        if (enumObj is not IMMDeviceEnumerator enumerator) return;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, role, out IMMDevice device) != 0 || device is null) return;
            try
            {
                Guid iid = IidIAudioSessionManager2;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out object mgrObj) != 0 || mgrObj is not IAudioSessionManager2 mgr) return;
                try
                {
                    if (mgr.GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum) != 0 || sessionEnum is null) return;
                    try
                    {
                        if (sessionEnum.GetCount(out int count) != 0) return;
                        for (int i = 0; i < count; i++)
                        {
                            if (sessionEnum.GetSession(i, out IAudioSessionControl2 ctrl) != 0 || ctrl is null) continue;
                            try
                            {
                                if (ctrl.GetProcessId(out uint pid) == 0 && targetPids.Contains(pid) && ctrl is ISimpleAudioVolume sv)
                                {
                                    action(sv);
                                }
                            }
                            finally { Marshal.ReleaseComObject(ctrl); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(sessionEnum); }
                }
                finally { Marshal.ReleaseComObject(mgr); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private static bool WithEndpointVolume(Func<IAudioEndpointVolume, bool> fn)
    {
        Type? enumType = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
        if (enumType is null) return false;
        object? enumObj = Activator.CreateInstance(enumType);
        if (enumObj is not IMMDeviceEnumerator enumerator) return false;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out IMMDevice device) != 0 || device is null) return false;
            try
            {
                Guid iid = IidIAudioEndpointVolume;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out object epObj) != 0 || epObj is not IAudioEndpointVolume ep) return false;
                try { return fn(ep); }
                finally { Marshal.ReleaseComObject(ep); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    public static bool TryGetVolume(out float volume01, out bool isMuted)
    {
        volume01 = 1f;
        isMuted = false;

        try
        {
            var spotifyPids = GetSpotifyPids();
            if (spotifyPids.Count == 0)
            {
                return false;
            }

            bool found = false;
            float foundVol = 1f;
            bool foundMute = false;

            ForEachSpotifyVolume(spotifyPids, vol =>
            {
                if (vol.GetMasterVolume(out float v) == 0 && vol.GetMute(out bool m) == 0)
                {
                    foundVol = v;
                    foundMute = m;
                    found = true;
                }
            });

            volume01 = foundVol;
            isMuted = foundMute;
            return found;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetVolume(float volume01)
    {
        float clamped = Math.Clamp(volume01, 0f, 1f);
        try
        {
            var spotifyPids = GetSpotifyPids();
            if (spotifyPids.Count == 0)
            {
                return false;
            }

            bool anySet = false;
            Guid ctx = Guid.Empty;
            ForEachSpotifyVolume(spotifyPids, vol =>
            {
                if (vol.SetMasterVolume(clamped, ref ctx) == 0)
                {
                    anySet = true;
                }
            });
            return anySet;
        }
        catch
        {
            return false;
        }
    }

    public static bool ToggleMute()
    {
        if (!TryGetVolume(out _, out bool currentlyMuted))
        {
            return false;
        }

        try
        {
            var spotifyPids = GetSpotifyPids();
            bool anySet = false;
            Guid ctx = Guid.Empty;
            ForEachSpotifyVolume(spotifyPids, vol =>
            {
                if (vol.SetMute(!currentlyMuted, ref ctx) == 0)
                {
                    anySet = true;
                }
            });
            return anySet;
        }
        catch
        {
            return false;
        }
    }

    private static HashSet<uint> GetSpotifyPids()
    {
        var pids = new HashSet<uint>();
        foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName("Spotify"))
        {
            try
            {
                pids.Add((uint)p.Id);
            }
            finally
            {
                p.Dispose();
            }
        }
        return pids;
    }

    private static void ForEachSpotifyVolume(HashSet<uint> spotifyPids, Action<ISimpleAudioVolume> action)
    {
        Type? enumType = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
        if (enumType is null) return;

        object? enumObj = Activator.CreateInstance(enumType);
        if (enumObj is not IMMDeviceEnumerator enumerator) return;

        try
        {
            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out IMMDevice device) != 0 || device is null)
            {
                return;
            }

            try
            {
                Guid iid = IidIAudioSessionManager2;
                if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object mgrObj) != 0 || mgrObj is not IAudioSessionManager2 mgr)
                {
                    return;
                }

                try
                {
                    if (mgr.GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum) != 0 || sessionEnum is null)
                    {
                        return;
                    }

                    try
                    {
                        if (sessionEnum.GetCount(out int count) != 0) return;
                        for (int i = 0; i < count; i++)
                        {
                            if (sessionEnum.GetSession(i, out IAudioSessionControl2 ctrl) != 0 || ctrl is null)
                            {
                                continue;
                            }

                            try
                            {
                                if (ctrl.GetProcessId(out uint pid) == 0 && spotifyPids.Contains(pid))
                                {
                                    if (ctrl is ISimpleAudioVolume simpleVol)
                                    {
                                        action(simpleVol);
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(ctrl);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(sessionEnum);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(mgr);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, [MarshalAs(UnmanagedType.IUnknown)] out object ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int GetAudioSessionControl(ref Guid AudioSessionGuid, int StreamFlags, [MarshalAs(UnmanagedType.IUnknown)] out object SessionControl);
        int GetSimpleAudioVolume(ref Guid AudioSessionGuid, int StreamFlags, [MarshalAs(UnmanagedType.IUnknown)] out object AudioVolume);
        int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        int GetCount(out int SessionCount);
        int GetSession(int SessionCount, out IAudioSessionControl2 Session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        int GetState(out int pRetVal);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        int GetGroupingParam(out Guid pRetVal);
        int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        int RegisterAudioSessionNotification([MarshalAs(UnmanagedType.IUnknown)] object NewNotifications);
        int UnregisterAudioSessionNotification([MarshalAs(UnmanagedType.IUnknown)] object NewNotifications);
        int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int GetProcessId(out uint pRetVal);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        int SetMasterVolume(float fLevel, ref Guid EventContext);
        int GetMasterVolume(out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
