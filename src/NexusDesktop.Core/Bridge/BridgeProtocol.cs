using System.Text.Json;
using System.Text.RegularExpressions;

namespace NexusDesktop.Core.Bridge;

/// <summary>Messages the renderer may send to the host. Anything else is rejected.</summary>
public abstract record RendererMessage;
public sealed record ReadyMessage(string Info) : RendererMessage;
public sealed record LogMessage(string Level, string Text) : RendererMessage;
public sealed record InvokeActionMessage(int RequestId, string ActionId) : RendererMessage;
public sealed record SubscribeMessage(IReadOnlyList<string> Channels) : RendererMessage;
public sealed record UnsubscribeMessage(IReadOnlyList<string> Channels) : RendererMessage;
public sealed record ExitCommandModeMessage : RendererMessage;
/// <summary>The user pressed Ctrl+, in the room: open the settings window.</summary>
public sealed record OpenSettingsMessage : RendererMessage;
/// <summary>The page switched the room's light mode (on, moody or off).</summary>
public sealed record LightModeMessage(string Mode) : RendererMessage;
/// <summary>The user clicked a hologram row (Index >= 0) or the hologram's notice (Index -1: connect, retry) (D54).</summary>
public sealed record OpenFeedItemMessage(string Panel, int Index) : RendererMessage;
/// <summary>The user moved, resized or folded a window hologram (D54).</summary>
public sealed record HudLayoutMessage(string Panel, Config.HudPanel Layout) : RendererMessage;
/// <summary>The now-playing display's volume slider moved: Spotify's Volume Mixer level, 0..100 (D65).</summary>
public sealed record MediaVolumeMessage(int Percent) : RendererMessage;
/// <summary>The now-playing timeline was clicked or dragged: play Spotify's track from this many seconds (D75).</summary>
public sealed record MediaSeekMessage(double Seconds) : RendererMessage;
/// <summary>The audio dial's ring moved, 0..100: Sonar's master volume, or without Sonar the Windows volume (D74).</summary>
public sealed record AudioVolumeMessage(int Percent) : RendererMessage;
/// <summary>Diagnostics replies (stats, object screen positions); only used by the --dev control pipe.</summary>
public sealed record DiagnosticsMessage(string Kind, string Json) : RendererMessage;
/// <summary>The page's heartbeat for the watchdog (D70): frames that failed since the last one, and a lost WebGL context.</summary>
public sealed record AliveMessage(int DrawErrors, bool GlLost) : RendererMessage;
/// <summary>The page generated sky event Id (D85): when its afterglow starts and when it ends, in event seconds.</summary>
public sealed record SkyEventInfoMessage(long Id, double AfterglowFrom, double End, string? Summary) : RendererMessage;

/// <summary>
/// Parses and validates renderer messages. The renderer is treated as untrusted: size, type, field types and
/// lengths are all checked here, before any other host code sees the data.
/// </summary>
public static partial class BridgeProtocol
{
    public const int MaxMessageBytes = 16 * 1024;
    public const int MaxChannels = 32;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$")] private static partial Regex IdPattern();
    [GeneratedRegex("^[a-z0-9]+(\\.[a-zA-Z0-9_]+){0,3}$")] private static partial Regex ChannelPattern();

    public static bool TryParse(string json, out RendererMessage? message, out string error)
    {
        message = null; error = "";
        if (json == null || json.Length > MaxMessageBytes) { error = "message missing or too large"; return false; }
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("type", out var t) || t.ValueKind != JsonValueKind.String)
            { error = "message has no string 'type'"; return false; }

            switch (t.GetString())
            {
                case "ready":
                    message = new ReadyMessage(Str(r, "info", 500) ?? "");
                    return true;
                case "log":
                    {
                        var level = Str(r, "level", 8) ?? "info";
                        if (level is not ("debug" or "info" or "warn" or "error")) level = "info";
                        message = new LogMessage(level, Str(r, "msg", 2000) ?? "");
                        return true;
                    }
                case "invokeAction":
                    {
                        if (!r.TryGetProperty("requestId", out var rid) || rid.ValueKind != JsonValueKind.Number || !rid.TryGetInt32(out int id) || id < 0)
                        { error = "invokeAction needs a non-negative integer requestId"; return false; }
                        var action = Str(r, "action", 64);
                        if (action == null || !IdPattern().IsMatch(action)) { error = "invokeAction needs a valid action id"; return false; }
                        message = new InvokeActionMessage(id, action);
                        return true;
                    }
                case "subscribe":
                case "unsubscribe":
                    {
                        if (!r.TryGetProperty("channels", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() > MaxChannels)
                        { error = $"{t.GetString()} needs a 'channels' array of at most {MaxChannels}"; return false; }
                        var list = new List<string>();
                        foreach (var c in arr.EnumerateArray())
                        {
                            if (c.ValueKind != JsonValueKind.String || !ChannelPattern().IsMatch(c.GetString()!)) { error = "invalid channel name"; return false; }
                            list.Add(c.GetString()!);
                        }
                        message = t.GetString() == "subscribe" ? new SubscribeMessage(list) : new UnsubscribeMessage(list);
                        return true;
                    }
                case "exitCommandMode":
                    message = new ExitCommandModeMessage();
                    return true;
                case "openSettings":
                    message = new OpenSettingsMessage();
                    return true;
                case "lightMode":
                    {
                        var mode = Str(r, "mode", 8);
                        if (mode is not ("on" or "moody" or "off")) { error = "lightMode needs mode on, moody or off"; return false; }
                        message = new LightModeMessage(mode);
                        return true;
                    }
                case "openFeedItem":
                    {
                        var panel = Str(r, "panel", 16);
                        if (panel == null || Array.IndexOf(Config.HudLayoutStore.PanelIds, panel) < 0) { error = "openFeedItem needs a known panel"; return false; }
                        if (!r.TryGetProperty("index", out var ix) || ix.ValueKind != JsonValueKind.Number || !ix.TryGetInt32(out int index) || index < -1 || index > 199)
                        { error = "openFeedItem needs an index -1..199"; return false; }
                        message = new OpenFeedItemMessage(panel, index);
                        return true;
                    }
                case "hudLayout":
                    {
                        var panel = Str(r, "panel", 16);
                        if (panel == null || Array.IndexOf(Config.HudLayoutStore.PanelIds, panel) < 0) { error = "hudLayout needs a known panel"; return false; }
                        if (!Num(r, "from", out var from) || !Num(r, "to", out var to) || !Num(r, "bottom", out var bottom) || !Num(r, "top", out var top))
                        { error = "hudLayout needs numbers from, to, bottom and top"; return false; }
                        if (!r.TryGetProperty("collapsed", out var col) || col.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        { error = "hudLayout needs a boolean collapsed"; return false; }
                        var layout = new Config.HudPanel(from, to, bottom, top, col.GetBoolean());
                        if (!Config.HudLayoutStore.IsValid(layout)) { error = "hudLayout is outside the window or too small"; return false; }
                        message = new HudLayoutMessage(panel, layout);
                        return true;
                    }
                case "mediaVolume":
                    {
                        if (!r.TryGetProperty("value", out var mv) || mv.ValueKind != JsonValueKind.Number || !mv.TryGetInt32(out int percent) || percent is < 0 or > 100)
                        { error = "mediaVolume needs an integer value 0..100"; return false; }
                        message = new MediaVolumeMessage(percent);
                        return true;
                    }
                case "mediaSeek":
                    {
                        // seconds into the track; a day is far beyond any track and keeps the value sane
                        if (!r.TryGetProperty("value", out var ms) || ms.ValueKind != JsonValueKind.Number || !ms.TryGetDouble(out double seconds)
                            || !double.IsFinite(seconds) || seconds is < 0 or > 86400)
                        { error = "mediaSeek needs a value in seconds, 0..86400"; return false; }
                        message = new MediaSeekMessage(seconds);
                        return true;
                    }
                case "audioVolume":
                    {
                        if (!r.TryGetProperty("value", out var av) || av.ValueKind != JsonValueKind.Number || !av.TryGetInt32(out int percent) || percent is < 0 or > 100)
                        { error = "audioVolume needs an integer value 0..100"; return false; }
                        message = new AudioVolumeMessage(percent);
                        return true;
                    }
                case "alive":
                    {
                        // the watchdog's heartbeat (D70)
                        if (!r.TryGetProperty("drawErrors", out var de) || de.ValueKind != JsonValueKind.Number || !de.TryGetInt32(out int errors) || errors < 0)
                        { error = "alive needs a non-negative integer drawErrors"; return false; }
                        if (!r.TryGetProperty("glLost", out var gl) || gl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        { error = "alive needs a boolean glLost"; return false; }
                        message = new AliveMessage(errors, gl.GetBoolean());
                        return true;
                    }
                case "skyEventInfo":
                    {
                        if (!r.TryGetProperty("id", out var sid) || sid.ValueKind != JsonValueKind.Number || !sid.TryGetInt64(out long evId) || evId < 1)
                        { error = "skyEventInfo needs a positive integer id"; return false; }
                        if (!Num(r, "afterglowFrom", out var from) || !Num(r, "end", out var end))
                        { error = "skyEventInfo needs numbers afterglowFrom and end"; return false; }
                        message = new SkyEventInfoMessage(evId, from, end, Str(r, "summary", 300));
                        return true;
                    }
                case "diag":
                    {
                        var kind = Str(r, "kind", 32);
                        if (kind is not ("stats" or "where")) { error = "unknown diag kind"; return false; }
                        message = new DiagnosticsMessage(kind, json);
                        return true;
                    }
                default:
                    error = $"unknown message type '{Trim(t.GetString(), 40)}'";
                    return false;
            }
        }
        catch (JsonException ex) { error = "invalid JSON: " + ex.Message; return false; }
    }

    static string? Str(JsonElement r, string name, int max)
    {
        if (!r.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return null;
        var s = v.GetString()!;
        return s.Length > max ? s[..max] : s;
    }

    static bool Num(JsonElement r, string name, out double value)
    {
        value = 0;
        return r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out value) && double.IsFinite(value);
    }

    static string Trim(string? s, int n) => s == null ? "" : s.Length > n ? s[..n] + "…" : s;
}
