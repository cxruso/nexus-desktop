using System.Text.Json;

namespace NexusDesktop.Core.Config;

/// <summary>
/// The whole user configuration (room.json). Version 1.
/// Sections and objects are data: new object types need a renderer module, not changes here.
/// </summary>
public sealed class RoomConfig
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public PerformanceSettings Performance { get; set; } = new();
    public GamingSettings Gaming { get; set; } = new();
    public InputSettings Input { get; set; } = new();
    public List<MonitorSettings> Monitors { get; set; } = new();
    public List<Viewpoint> Viewpoints { get; set; } = new();
    public List<Section> Sections { get; set; } = new();
    public List<ActionDef> Actions { get; set; } = new();
    /// <summary>The window holograms' live feeds (D54).</summary>
    public FeedSettings Feeds { get; set; } = new();
}

public sealed class FeedSettings
{
    public DiscordFeedSettings Discord { get; set; } = new();
    public TwitchFeedSettings Twitch { get; set; } = new();
}

/// <summary>
/// A bot's posts in one channel. The token is not stored here: it is read, when needed, from the bot's own config file
/// (the user's choice: no second copy), field TokenField at its top level.
/// </summary>
public sealed class DiscordFeedSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>The bot's config file (JSON); environment variables such as %USERPROFILE% are expanded.</summary>
    public string BotConfigFile { get; set; } = "";
    public string TokenField { get; set; } = "bot_token";
    public string ChannelId { get; set; } = "";
    public int PollSeconds { get; set; } = 20;
}

/// <summary>The user's followed Twitch channels that are live (a public app: only its client id is needed).</summary>
public sealed class TwitchFeedSettings
{
    public bool Enabled { get; set; } = true;
    public string ClientId { get; set; } = "";
    public int PollSeconds { get; set; } = 60;
}

public sealed class PerformanceSettings
{
    /// <summary>A covered monitor's renderer is frozen after this many seconds.</summary>
    public int SuspendAfterSeconds { get; set; } = 10;
    /// <summary>When every monitor has been hidden this long, the renderer is unloaded entirely (0 = never).</summary>
    public int UnloadAfterHiddenMinutes { get; set; } = 10;
    /// <summary>Subtle continuous animation when the desktop is visible and nothing else needs the GPU.</summary>
    public bool AmbientAnimation { get; set; } = true;
    /// <summary>Frames per second while something moves (camera, hover, fades). Paced to the display: frames land on
    /// every N-th refresh, N chosen so refresh/N is closest to this; at or above the refresh rate, every refresh.
    /// The user chose 280 (every refresh of their 279 Hz monitor): a move takes ~0.7 s, so the cost is brief.</summary>
    public int MaxFps { get; set; } = 280;
    /// <summary>Frames per second of the ambient animation (idle), paced the same way. 60 gives 55.6 on 279 Hz;
    /// the user found 92 no better than that (the ambient motion is slow) and it costs ~15 W more.</summary>
    public int AmbientFps { get; set; } = 60;
    /// <summary>Which monitors run the ambient animation: "primary" (the user's choice: the second monitor shows the
    /// same room, so animating it doubles the idle cost for little) or "all". The others draw only on changes.</summary>
    public string AmbientMonitors { get; set; } = AmbientMonitorModes.Primary;
}

public static class AmbientMonitorModes
{
    public const string Primary = "primary";
    public const string All = "all";
    public static readonly string[] Valid = [Primary, All];
}

public sealed class GamingSettings
{
    /// <summary>Process names (e.g. "deadlock.exe") always treated as games.</summary>
    public List<string> AlwaysGames { get; set; } = new();
    /// <summary>Process names never treated as games, even fullscreen. Overrides everything else.</summary>
    public List<string> NeverGames { get; set; } = new() { "wallpaper32.exe", "wallpaper64.exe" };
    /// <summary>A fullscreen foreground program installed in a Steam library counts as a game.</summary>
    public bool DetectSteamLibrary { get; set; } = true;
    /// <summary>While a game runs in the background, visible monitors stop ambient animation.</summary>
    public bool StaticWhileGameInBackground { get; set; } = true;
}

public sealed class InputSettings
{
    public string CommandHotkey { get; set; } = "Ctrl+Alt+Shift+Space";
    public string KillHotkey { get; set; } = "Ctrl+Alt+Shift+Q";
    /// <summary>Opens the settings window from anywhere (D51). In command mode Ctrl+, does the same.</summary>
    public string SettingsHotkey { get; set; } = "Ctrl+Alt+Shift+S";
    /// <summary>Open command mode on the main monitor when the app starts. Off by default (D83): programs started at
    /// the same time opened behind it. Only right after start-up: a room that first loads later stays in desktop mode.</summary>
    public bool StartInCommandMode { get; set; } = false;
}

public sealed class MonitorSettings
{
    /// <summary>0-based, in the order Windows lists the monitors (primary is not necessarily 0).</summary>
    public int Index { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Viewpoint shown when the room loads on this monitor.</summary>
    public string Viewpoint { get; set; } = "";
}

public sealed class Viewpoint
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public double[] Position { get; set; } = { 0, 1.6, 4 };
    public double[] Target { get; set; } = { 0, 1.2, 0 };
    /// <summary>Optional key (in command mode) that jumps to this viewpoint, e.g. "1".</summary>
    public string? Key { get; set; }
}

public sealed class Section
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>Section origin in room coordinates (metres).</summary>
    public double[] Origin { get; set; } = { 0, 0, 0 };
    /// <summary>Rotation around the vertical axis, degrees.</summary>
    public double RotationY { get; set; }
    /// <summary>Viewpoint that shows this section best.</summary>
    public string? Viewpoint { get; set; }
    public List<RoomObject> Objects { get; set; } = new();
}

public sealed class RoomObject
{
    public string Id { get; set; } = "";
    /// <summary>Renderer object type, e.g. "console", "screen", "metric", "clock". Unknown types render as a placeholder.</summary>
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>Position relative to the section origin (metres).</summary>
    public double[] Position { get; set; } = { 0, 0, 0 };
    public double RotationY { get; set; }
    public double Scale { get; set; } = 1;
    /// <summary>Id of the action run when the object is activated.</summary>
    public string? Action { get; set; }
    /// <summary>Telemetry channels this object displays (widgets).</summary>
    public List<string> Channels { get; set; } = new();
    /// <summary>Type-specific settings, passed to the renderer unchanged.</summary>
    public Dictionary<string, JsonElement> Props { get; set; } = new();
}

public static class ActionTypes
{
    public const string Launch = "launch", Open = "open", Url = "url", Viewpoint = "viewpoint", App = "app", Lights = "lights", Media = "media", Audio = "audio", System = "system";
    public static readonly string[] All = { Launch, Open, Url, Viewpoint, App, Lights, Media, Audio, System };
    /// <summary>
    /// Targets of a system action (D78): "shutdown-dialog" opens Windows' own Shut Down dialog (shut down, restart,
    /// sign out, switch user; Esc cancels). Nothing here shuts down by itself: a stray click costs one Esc.
    /// </summary>
    public static readonly string[] SystemTargets = { "shutdown-dialog" };
    /// <summary>Targets of an audio action (D74): where SteelSeries Sonar sends its four playback channels.</summary>
    public static readonly string[] AudioTargets = { "toggle-output", "headset", "speakers" };
    /// <summary>Targets of a lights action: step to the next mode, or set one.</summary>
    public static readonly string[] LightTargets = { "cycle", "on", "moody", "off" };
    /// <summary>Targets of a media action, sent to Spotify's Windows media session.</summary>
    public static readonly string[] MediaTargets = { "play-pause", "next" };
}

public sealed class ActionDef
{
    public string Id { get; set; } = "";
    /// <summary>launch (program or shell target), open (file/folder), url (http/https), viewpoint (camera),
    /// app (an installed app by the name its Start-menu entry shows, e.g. "Vivaldi"; works for Store apps too),
    /// lights (the room's light mode, handled in the room itself: cycle, on, moody or off),
    /// media (Spotify through Windows' media session: play-pause or next).</summary>
    public string Type { get; set; } = "";
    public string Target { get; set; } = "";
    public string? Args { get; set; }
    public string Label { get; set; } = "";
}
