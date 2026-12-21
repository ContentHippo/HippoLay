using System.Drawing;

namespace HippoLay.Models;

public enum OverlayCorner
{
    TopLeft,
    TopRight,
    BottomRight,
    BottomLeft
}

public enum OverlayColorTheme
{
    SteamGreen,     // #8BC53F (Classic Steam FPS counter green)
    BrightGreen,    // #00FF00 (High-contrast neon green)
    SteamCyan,      // #57CBDE (Classic Steam accent cyan)
    CleanWhite      // #FFFFFF (Clean white)
}

public enum OverlayLayoutMode
{
    SingleLine,     // FPS 144 | GPU 62°C 98% | CPU 58°C 42% | RAM 14.2GB
    MultiLine       // Stacked compact Steam-style block
}

public enum RamDisplayFormat
{
    Gigabytes,      // 14.2GB
    Percentage,     // 44%
    Both            // 14.2GB (44%)
}

public enum OverlayActivationMode
{
    GamesAutoDetect,    // Steam/Epic/launcher paths + custom list + fullscreen 3D apps
    GamesStrict,        // Only Steam/Epic/launcher paths + custom game list
    AlwaysShow          // Always visible on desktop and games
}

public enum DashboardThemePreset
{
    PorscheAcid,
    McLarenPapaya,
    CyberCyan,
    FerrariRosso,
    AmethystNeon,
    StealthWhite,
    Custom,
    Recon
}

public enum DashboardViewMode
{
    Bento,
    Minimal,
    Cockpit
}

public enum CrosshairStyle
{
    Dot,
    Cross,
    CircleDot,
    Chevron,
    TShape
}

public enum AudioMixerChannel
{
    Music = 0,
    Game = 1,
    Discord = 2,
    Browser = 3
}

public readonly record struct DashboardPalette(
    Color Primary,
    Color Secondary,
    Color BgTop,
    Color BgBottom,
    Color CardBg
);

public sealed class OverlaySettings
{
    public OverlayActivationMode ActivationMode { get; set; } = OverlayActivationMode.GamesAutoDetect;
    public OverlayCorner Corner { get; set; } = OverlayCorner.TopLeft;
    public bool UseCustomHudPosition { get; set; } = false;
    // Physical-pixel offsets relative to the effective gaming-monitor viewport.
    public int HudOffsetX { get; set; } = 0;
    public int HudOffsetY { get; set; } = 0;
    public OverlayColorTheme ColorTheme { get; set; } = OverlayColorTheme.SteamGreen;
    public OverlayColorTheme LastAccentTheme { get; set; } = OverlayColorTheme.SteamGreen;
    public OverlayLayoutMode LayoutMode { get; set; } = OverlayLayoutMode.MultiLine;
    public RamDisplayFormat RamFormat { get; set; } = RamDisplayFormat.Both;

    public bool Visible { get; set; } = true;
    public bool ShowFps { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowCpu { get; set; } = true;
    public bool ShowRam { get; set; } = false;
    public bool ShowPing { get; set; } = false;
    public bool ShowClockInOverlay { get; set; } = false;
    public bool ShowFrameTimeInOverlay { get; set; } = false;
    public bool ShowOnePctLowInOverlay { get; set; } = false;
    public bool ShowPointOnePctLowInOverlay { get; set; } = false;
    public bool ShowOverlayFrameGraph { get; set; } = false;
    public bool ShowVramInOverlay { get; set; } = false;
    public bool ShowPowerInOverlay { get; set; } = false;
    public bool ShowMicMuteInOverlay { get; set; } = false;
    public bool ShowStopwatchInOverlay { get; set; } = false;
    public bool ShowNetworkInOverlay { get; set; } = false;
    public bool OverlayPillBackground { get; set; } = false;
    public bool OverlayTextOutline { get; set; } = true;
    public bool UseFahrenheit { get; set; } = false;
    public int FpsTargetCap { get; set; } = 144;
    public bool SmoothAnimationsEnabled { get; set; } = true;
    public bool AudioFeedbackEnabled { get; set; } = true;

    public string FontFamily { get; set; } = "Consolas";
    public float FontSizePt { get; set; } = 10.5f;
    public int MarginPx { get; set; } = 12;
    public bool CenterHudOnUltrawide { get; set; } = false;
    // 0 = physical gaming monitor, 16 / 21 / 32 = explicit preview aspect.
    public int HudPreviewAspect { get; set; } = 0;
    public byte Opacity { get; set; } = 245;
    public int RefreshIntervalMs { get; set; } = 500;

    public DashboardThemePreset DashboardTheme { get; set; } = DashboardThemePreset.PorscheAcid;
    public DashboardViewMode DashboardView { get; set; } = DashboardViewMode.Bento;
    public int CustomPrimaryArgb { get; set; } = Color.FromArgb(255, 0x8B, 0xC5, 0x3F).ToArgb();
    public int CustomSecondaryArgb { get; set; } = Color.FromArgb(255, 0x00, 0xE5, 0xFF).ToArgb();
    public int CustomBgArgb { get; set; } = Color.FromArgb(255, 11, 14, 20).ToArgb();
    public int CustomCardArgb { get; set; } = Color.FromArgb(230, 18, 23, 32).ToArgb();
    public bool DashboardShowShiftLights { get; set; } = true;
    public bool DashboardShowTrace { get; set; } = true;
    public bool DashboardShowFpsCard { get; set; } = true;
    public bool DashboardShowGpuCard { get; set; } = true;
    public bool DashboardShowCpuCard { get; set; } = true;
    public bool DashboardShowRamCard { get; set; } = true;
    public bool WidgetClockEnabled { get; set; } = true;
    public bool WidgetActiveAppEnabled { get; set; } = true;
    public bool WidgetFpsStatsEnabled { get; set; } = true;
    public bool WidgetSpotifyEnabled { get; set; } = true;
    public bool WidgetNetworkEnabled { get; set; } = false;
    public bool WidgetStorageEnabled { get; set; } = false;
    public bool MiniBarDockMode { get; set; } = false;
    public List<int> DashboardCardOrder { get; set; } = [0, 1, 2, 3];

    public bool IsDayMode { get; set; } = false;
    public bool AutoUpdateEnabled { get; set; } = true;
    public string UpdateManifestUrl { get; set; } = "ContentHippo/HippoLay";
    public string LastSeenVersion { get; set; } = string.Empty;
    public bool AutoMinimizeOnGame { get; set; } = false;
    public bool SafeAntiCheatMode { get; set; } = false;

    public bool AutoPowerPlanEnabled { get; set; } = false;
    public bool AutoGameBoostEnabled { get; set; } = false;
    public bool ShowMatchRecapOnExit { get; set; } = true;
    public bool ThermalAlertsEnabled { get; set; } = false;
    public int ThermalAlertThresholdC { get; set; } = 85;
    public bool BenchmarkLoggingEnabled { get; set; } = false;
    public bool DiscordRpcEnabled { get; set; } = false;
    public bool PerGameProfilesEnabled { get; set; } = false;
    public Dictionary<string, GameOverlayProfile> GameProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool CrosshairEnabled { get; set; } = false;
    public CrosshairStyle CrosshairStyle { get; set; } = CrosshairStyle.Cross;
    public int CrosshairColorArgb { get; set; } = Color.FromArgb(255, 0, 255, 110).ToArgb();
    public int CrosshairSizePx { get; set; } = 12;
    public int CrosshairGapPx { get; set; } = 3;
    public int CrosshairThicknessPx { get; set; } = 2;
    public bool CrosshairCenterDot { get; set; } = false;
    public bool CrosshairOutline { get; set; } = true;

    public int HotkeyToggleColor { get; set; } = 0x30078;          // Ctrl+Shift+F9
    public int HotkeyToggleHud { get; set; } = 0x30079;            // Ctrl+Shift+F10
    public int HotkeyCycleCorner { get; set; } = 0x3007A;          // Ctrl+Shift+F11
    public int HotkeyToggleDashboard { get; set; } = 0x3007B;      // Ctrl+Shift+F12
    public int HotkeyScreenshot { get; set; } = 0x30077;           // Ctrl+Shift+F8
    public int HotkeyMicMute { get; set; } = 0x3004D;              // Ctrl+Shift+M
    public int HotkeyStopwatch { get; set; } = 0x30054;            // Ctrl+Shift+T

    public List<string> SpotifyQuickPicks { get; set; } =
    [
        "Lofi Beats",
        "Synthwave Gaming",
        "Phonky Town",
        "Blinding Lights - The Weeknd"
    ];

    public List<string> CustomGameExes { get; set; } =
    [
        "FortniteClient-Win64-Shipping.exe",
        "FortniteClient-Win64-Shipping_EAC.exe",
        "FortniteClient-Win64-Shipping_BE.exe",
        "VALORANT-Win64-Shipping.exe",
        "cs2.exe",
        "dota2.exe",
        "r5apex.exe",
        "Overwatch.exe",
        "RocketLeague.exe",
        "GTA5.exe",
        "RobloxPlayerBeta.exe",
        "Minecraft.Windows.exe",
        "javaw.exe"
    ];

    public List<string> GamePathKeywords { get; set; } =
    [
        @"\steamapps\common\",
        @"\Epic Games\",
        @"\Riot Games\",
        @"\Ubisoft Game Launcher\games\",
        @"\GOG Galaxy\Games\",
        @"\EA Games\",
        @"\Origin Games\",
        @"\Battle.net\",
        @"\XboxGames\"
    ];

    public List<string> ExcludedExes { get; set; } =
    [
        "explorer.exe",
        "steam.exe",
        "steamwebhelper.exe",
        "EpicGamesLauncher.exe",
        "EpicWebHelper.exe",
        "EADesktop.exe",
        "EALauncher.exe",
        "Battle.net.exe",
        "upc.exe",
        "GalaxyClient.exe",
        "RiotClientServices.exe",
        "Discord.exe",
        "chrome.exe",
        "msedge.exe",
        "firefox.exe",
        "opera.exe",
        "brave.exe",
        "obs64.exe",
        "ApplicationFrameHost.exe",
        "ShellExperienceHost.exe",
        "SearchHost.exe",
        "Taskmgr.exe",
        "Code.exe",
        "devenv.exe",
        "Spotify.exe",
        "vlc.exe",
        "WindowsTerminal.exe",
        "wt.exe",
        "powershell.exe",
        "pwsh.exe",
        "cmd.exe",
        "wallpaper32.exe",
        "wallpaper64.exe",
        "webwallpaper32.exe",
        "opera_gx.exe",
        "vivaldi.exe",
        "arc.exe",
        "zen.exe",
        "Slack.exe",
        "Teams.exe",
        "ms-teams.exe",
        "Zoom.exe",
        "Notepad.exe",
        "notepad++.exe",
        "WINWORD.EXE",
        "EXCEL.EXE",
        "POWERPNT.EXE"
    ];

    public Color ResolveTextColor() => ColorTheme switch
    {
        OverlayColorTheme.SteamGreen => Color.FromArgb(255, 0x8B, 0xC5, 0x3F),
        OverlayColorTheme.BrightGreen => Color.FromArgb(255, 0x00, 0xFF, 0x00),
        OverlayColorTheme.SteamCyan => Color.FromArgb(255, 0x57, 0xCB, 0xDE),
        OverlayColorTheme.CleanWhite => Color.FromArgb(255, 0xFF, 0xFF, 0xFF),
        _ => Color.FromArgb(255, 0x8B, 0xC5, 0x3F)
    };

    public DashboardPalette ResolveDashboardPalette()
    {
        DashboardPalette dark = DashboardTheme switch
        {
            DashboardThemePreset.PorscheAcid => new(
                Color.FromArgb(255, 0x8B, 0xC5, 0x3F),
                Color.FromArgb(255, 0x00, 0xE5, 0xFF),
                Color.FromArgb(255, 11, 14, 20),
                Color.FromArgb(255, 6, 8, 12),
                Color.FromArgb(225, 17, 22, 31)),

            DashboardThemePreset.McLarenPapaya => new(
                Color.FromArgb(255, 0xFF, 0x80, 0x00),
                Color.FromArgb(255, 0xFF, 0xC3, 0x00),
                Color.FromArgb(255, 16, 12, 10),
                Color.FromArgb(255, 8, 6, 5),
                Color.FromArgb(225, 25, 19, 16)),

            DashboardThemePreset.CyberCyan => new(
                Color.FromArgb(255, 0x00, 0xE5, 0xFF),
                Color.FromArgb(255, 0x38, 0xBD, 0xF8),
                Color.FromArgb(255, 8, 13, 22),
                Color.FromArgb(255, 4, 7, 13),
                Color.FromArgb(225, 14, 22, 36)),

            DashboardThemePreset.FerrariRosso => new(
                Color.FromArgb(255, 0xFF, 0x2A, 0x3C),
                Color.FromArgb(255, 0xFF, 0x9F, 0x1C),
                Color.FromArgb(255, 16, 9, 11),
                Color.FromArgb(255, 8, 4, 6),
                Color.FromArgb(225, 26, 15, 18)),

            DashboardThemePreset.AmethystNeon => new(
                Color.FromArgb(255, 0xC0, 0x84, 0xFC),
                Color.FromArgb(255, 0xF4, 0x72, 0xB6),
                Color.FromArgb(255, 13, 10, 20),
                Color.FromArgb(255, 7, 5, 12),
                Color.FromArgb(225, 22, 17, 33)),

            DashboardThemePreset.StealthWhite => new(
                Color.FromArgb(255, 0xF8, 0xFA, 0xFC),
                Color.FromArgb(255, 0x94, 0xA3, 0xB8),
                Color.FromArgb(255, 12, 13, 16),
                Color.FromArgb(255, 7, 8, 10),
                Color.FromArgb(225, 22, 24, 29)),

            DashboardThemePreset.Recon => new(
                Color.FromArgb(255, 0xBE, 0xDB, 0x8A),
                Color.FromArgb(255, 0xD9, 0xB7, 0x77),
                Color.FromArgb(255, 18, 23, 21),
                Color.FromArgb(255, 8, 12, 11),
                Color.FromArgb(240, 25, 33, 29)),

            DashboardThemePreset.Custom => new(
                Color.FromArgb(CustomPrimaryArgb),
                Color.FromArgb(CustomSecondaryArgb),
                Color.FromArgb(CustomBgArgb),
                ControlPaint.Dark(Color.FromArgb(CustomBgArgb), 0.35f),
                Color.FromArgb(225, Color.FromArgb(CustomCardArgb))),

            _ => new(
                Color.FromArgb(255, 0x8B, 0xC5, 0x3F),
                Color.FromArgb(255, 0x00, 0xE5, 0xFF),
                Color.FromArgb(255, 11, 14, 20),
                Color.FromArgb(255, 6, 8, 12),
                Color.FromArgb(225, 17, 22, 31))
        };

        if (!IsDayMode) return dark;

        Color p = DashboardTheme == DashboardThemePreset.StealthWhite ? Color.FromArgb(255, 30, 41, 59) : ControlPaint.Dark(dark.Primary, 0.15f);
        Color s = DashboardTheme == DashboardThemePreset.StealthWhite ? Color.FromArgb(255, 71, 85, 105) : ControlPaint.Dark(dark.Secondary, 0.15f);
        return new DashboardPalette(p, s, Color.FromArgb(255, 241, 245, 249), Color.FromArgb(255, 226, 232, 240), Color.FromArgb(250, 255, 255, 255));
    }
}

public sealed class GameOverlayProfile
{
    public OverlayCorner Corner { get; set; } = OverlayCorner.TopLeft;
    public bool UseCustomHudPosition { get; set; } = false;
    public int HudOffsetX { get; set; } = 0;
    public int HudOffsetY { get; set; } = 0;
    public OverlayColorTheme ColorTheme { get; set; } = OverlayColorTheme.SteamGreen;
    public OverlayLayoutMode LayoutMode { get; set; } = OverlayLayoutMode.MultiLine;
}
