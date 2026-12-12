using System.Text.RegularExpressions;
using NexusDesktop.Core.Input;

namespace NexusDesktop.Core.Config;

/// <summary>Checks a config for anything that would break the app or let a bad value reach Windows. Returns readable errors.</summary>
public static partial class ConfigValidator
{
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$")] private static partial Regex IdPattern();
    [GeneratedRegex("^[a-z0-9]+(\\.[a-zA-Z0-9_]+){0,3}$")] private static partial Regex ChannelPattern();
    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")] private static partial Regex TypePattern();

    public const double MaxCoordinate = 100;

    public static List<string> Validate(RoomConfig? c)
    {
        var e = new List<string>();
        if (c == null) { e.Add("config is empty"); return e; }
        if (c.Version != RoomConfig.CurrentVersion) e.Add($"version {c.Version} is not supported (expected {RoomConfig.CurrentVersion})");

        var p = c.Performance ?? new();
        if (p.SuspendAfterSeconds is < 1 or > 3600) e.Add("performance.suspendAfterSeconds must be 1..3600");
        if (p.UnloadAfterHiddenMinutes is < 0 or > 1440) e.Add("performance.unloadAfterHiddenMinutes must be 0..1440");
        if (p.MaxFps is < 10 or > 500) e.Add("performance.maxFps must be 10..500");
        if (p.AmbientFps is < 5 or > 500) e.Add("performance.ambientFps must be 5..500");
        if (!AmbientMonitorModes.Valid.Contains(p.AmbientMonitors)) e.Add("performance.ambientMonitors must be primary or all");

        var g = c.Gaming ?? new();
        foreach (var n in (g.AlwaysGames ?? new()).Concat(g.NeverGames ?? new()))
            if (string.IsNullOrWhiteSpace(n) || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                e.Add($"gaming: '{n}' is not a valid process name");

        var i = c.Input ?? new();
        if (!Hotkey.TryParse(i.CommandHotkey, out _)) e.Add($"input.commandHotkey '{i.CommandHotkey}' is not a valid hotkey (needs a modifier, e.g. Ctrl+Alt+Space)");
        if (!Hotkey.TryParse(i.KillHotkey, out _)) e.Add($"input.killHotkey '{i.KillHotkey}' is not a valid hotkey");
        if (string.Equals(i.CommandHotkey?.Replace(" ", ""), i.KillHotkey?.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
            e.Add("input.commandHotkey and input.killHotkey must differ");
        if (!Hotkey.TryParse(i.SettingsHotkey, out _)) e.Add($"input.settingsHotkey '{i.SettingsHotkey}' is not a valid hotkey");
        else if (new[] { i.CommandHotkey, i.KillHotkey }.Any(h => string.Equals(h?.Replace(" ", ""), i.SettingsHotkey.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)))
            e.Add("input.settingsHotkey must differ from the other hotkeys");
        ValidateFeeds(c.Feeds, e);

        var viewpoints = Unique(c.Viewpoints, v => v.Id, "viewpoint", e);
        foreach (var v in c.Viewpoints ?? new())
        {
            Vec(v.Position, $"viewpoint '{v.Id}'.position", e);
            Vec(v.Target, $"viewpoint '{v.Id}'.target", e);
            if (v.Key != null && (v.Key.Length != 1 || !char.IsLetterOrDigit(v.Key[0]))) e.Add($"viewpoint '{v.Id}'.key must be one letter or digit");
        }
        foreach (var dup in (c.Viewpoints ?? new()).Where(v => v.Key != null).GroupBy(v => v.Key!.ToUpperInvariant()).Where(x => x.Count() > 1))
            e.Add($"viewpoint key '{dup.Key}' is used more than once");

        var actions = Unique(c.Actions, a => a.Id, "action", e);
        foreach (var a in c.Actions ?? new()) ValidateAction(a, viewpoints, e);

        var sections = Unique(c.Sections, s => s.Id, "section", e);
        var objectIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in c.Sections ?? new())
        {
            Vec(s.Origin, $"section '{s.Id}'.origin", e);
            Angle(s.RotationY, $"section '{s.Id}'.rotationY", e);
            if (s.Viewpoint != null && !viewpoints.Contains(s.Viewpoint)) e.Add($"section '{s.Id}' uses unknown viewpoint '{s.Viewpoint}'");
            foreach (var o in s.Objects ?? new())
            {
                var where = $"object '{o.Id}' in section '{s.Id}'";
                if (!IdPattern().IsMatch(o.Id ?? "")) e.Add($"{where}: id must be 1-64 letters, digits, '_', '.', '-'");
                else if (!objectIds.Add(o.Id!)) e.Add($"{where}: id is used more than once (object ids must be unique in the whole room)");
                if (!TypePattern().IsMatch(o.Type ?? "")) e.Add($"{where}: type must be lowercase letters, digits or '-'");
                if ((o.Label ?? "").Length > 80) e.Add($"{where}: label longer than 80 characters");
                Vec(o.Position, $"{where}.position", e);
                Angle(o.RotationY, $"{where}.rotationY", e);
                if (o.Scale is <= 0 or > 20 || double.IsNaN(o.Scale)) e.Add($"{where}: scale must be > 0 and <= 20");
                if (o.Action != null && !actions.Contains(o.Action)) e.Add($"{where}: unknown action '{o.Action}'");
                if (o.Type == DrawerFolders.Type) DrawerFolders.Validate(o, actions, where, e);
                foreach (var ch in o.Channels ?? new())
                    if (!ChannelPattern().IsMatch(ch)) e.Add($"{where}: channel '{ch}' is not a valid channel name");
            }
        }

        var monitorIdx = new HashSet<int>();
        foreach (var m in c.Monitors ?? new())
        {
            if (m.Index is < 0 or > 15) e.Add($"monitor index {m.Index} must be 0..15");
            else if (!monitorIdx.Add(m.Index)) e.Add($"monitor {m.Index} is configured more than once");
            if (!string.IsNullOrEmpty(m.Viewpoint) && !viewpoints.Contains(m.Viewpoint)) e.Add($"monitor {m.Index} uses unknown viewpoint '{m.Viewpoint}'");
        }
        if ((c.Viewpoints ?? new()).Count == 0) e.Add("at least one viewpoint is required");
        return e;
    }

    static void ValidateAction(ActionDef a, HashSet<string> viewpoints, List<string> e)
    {
        var where = $"action '{a.Id}'";
        if (!ActionTypes.All.Contains(a.Type)) { e.Add($"{where}: type must be one of {string.Join(", ", ActionTypes.All)}"); return; }
        if (string.IsNullOrWhiteSpace(a.Target)) { e.Add($"{where}: target is required"); return; }
        if (a.Target.Length > 1024 || (a.Args?.Length ?? 0) > 2048) e.Add($"{where}: target or args too long");
        switch (a.Type)
        {
            case ActionTypes.Url:
                if (!Uri.TryCreate(a.Target, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                    e.Add($"{where}: url actions must be http:// or https:// addresses");
                break;
            case ActionTypes.Viewpoint:
                if (!viewpoints.Contains(a.Target)) e.Add($"{where}: unknown viewpoint '{a.Target}'");
                break;
            case ActionTypes.Lights:
                if (!ActionTypes.LightTargets.Contains(a.Target)) e.Add($"{where}: lights target must be one of {string.Join(", ", ActionTypes.LightTargets)}");
                break;
            case ActionTypes.Media:
                if (!ActionTypes.MediaTargets.Contains(a.Target)) e.Add($"{where}: media target must be one of {string.Join(", ", ActionTypes.MediaTargets)}");
                break;
            case ActionTypes.Audio:
                if (!ActionTypes.AudioTargets.Contains(a.Target)) e.Add($"{where}: audio target must be one of {string.Join(", ", ActionTypes.AudioTargets)}");
                break;
            case ActionTypes.System:
                if (!ActionTypes.SystemTargets.Contains(a.Target)) e.Add($"{where}: system target must be one of {string.Join(", ", ActionTypes.SystemTargets)}");
                break;
        }
    }

    static HashSet<string> Unique<T>(List<T>? items, Func<T, string> id, string what, List<string> e)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var it in items ?? new())
        {
            var v = id(it) ?? "";
            if (!IdPattern().IsMatch(v)) e.Add($"{what} id '{v}' must be 1-64 letters, digits, '_', '.', '-'");
            else if (!set.Add(v)) e.Add($"{what} id '{v}' is used more than once");
        }
        return set;
    }

    static void ValidateFeeds(FeedSettings? f, List<string> e)
    {
        if (f == null) { e.Add("feeds is missing"); return; }
        var d = f.Discord;
        if (d == null) e.Add("feeds.discord is missing");
        else
        {
            if (d.ChannelId != "" && !Feeds.DiscordFeed.IsSnowflake(d.ChannelId)) e.Add("feeds.discord.channelId must be a Discord id (digits) or empty");
            if (!System.Text.RegularExpressions.Regex.IsMatch(d.TokenField ?? "", "^[A-Za-z0-9_]{1,64}$")) e.Add("feeds.discord.tokenField must be a plain field name");
            if (d.BotConfigFile == null || d.BotConfigFile.Length > 260) e.Add("feeds.discord.botConfigFile is too long");
            if (d.PollSeconds is < 10 or > 3600) e.Add("feeds.discord.pollSeconds must be 10..3600");
        }
        var t = f.Twitch;
        if (t == null) e.Add("feeds.twitch is missing");
        else
        {
            if (t.ClientId != "" && !System.Text.RegularExpressions.Regex.IsMatch(t.ClientId, "^[a-z0-9]{20,40}$")) e.Add("feeds.twitch.clientId must be a Twitch client id or empty");
            if (t.PollSeconds is < 30 or > 3600) e.Add("feeds.twitch.pollSeconds must be 30..3600");
        }
    }

    static void Vec(double[]? v, string where, List<string> e)
    {
        if (v == null || v.Length != 3) { e.Add($"{where} must have exactly 3 numbers [x, y, z]"); return; }
        if (v.Any(x => double.IsNaN(x) || double.IsInfinity(x) || Math.Abs(x) > MaxCoordinate)) e.Add($"{where} values must be finite and within ±{MaxCoordinate}");
    }

    static void Angle(double a, string where, List<string> e)
    {
        if (double.IsNaN(a) || double.IsInfinity(a) || Math.Abs(a) > 360) e.Add($"{where} must be within ±360 degrees");
    }
}
