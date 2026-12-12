using System.Text;
using System.Text.Json;

namespace NexusDesktop.Core.Config;

/// <summary>A screen of a station model that can hold shortcuts (a SCREEN_* node from the section's manifest).</summary>
public sealed record ShortcutScreen(string SectionId, string Surface, string Label, double Width, double Height)
{
    public override string ToString() => Label;
}

/// <summary>One shortcut on a screen, as the settings window edits it. ActionId is set for shortcuts read from the config.</summary>
public sealed record Shortcut(string Label, string Type, string Target, string? Args = null, string? ActionId = null);

/// <summary>
/// Reads and rewrites the app shortcuts (objects of type "app") on the station screens (Phase 6, D50). A screen
/// rewritten here loses its hand-made props.region values: the renderer then lays its shortcuts out as a grid, in
/// list order. Everything else in the config (other objects, keys, unused actions) is left as it is.
/// </summary>
public static class ScreenShortcuts
{
    /// <summary>Action types a screen shortcut may use.</summary>
    public static readonly string[] Types = { ActionTypes.App, ActionTypes.Launch, ActionTypes.Open, ActionTypes.Url };

    /// <summary>The SCREEN_* nodes a section's manifest lists ("screen" and "screens"), with their usable size.</summary>
    public static List<(string Node, double Width, double Height)> ReadManifest(string json)
    {
        var list = new List<(string, double, double)>();
        using var doc = JsonDocument.Parse(json);
        void Add(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("node", out var n) || n.ValueKind != JsonValueKind.String) return;
            double w = e.TryGetProperty("usableWidth", out var wv) && wv.ValueKind == JsonValueKind.Number ? wv.GetDouble() : 1;
            double h = e.TryGetProperty("usableHeight", out var hv) && hv.ValueKind == JsonValueKind.Number ? hv.GetDouble() : 1;
            list.Add((n.GetString()!, w, h));
        }
        if (doc.RootElement.TryGetProperty("screen", out var one)) Add(one);
        if (doc.RootElement.TryGetProperty("screens", out var many) && many.ValueKind == JsonValueKind.Array)
            foreach (var e in many.EnumerateArray()) Add(e);
        return list;
    }

    /// <summary>
    /// The screens that can hold shortcuts: every model screen of a configured section that has no other kind of
    /// object on it (clock, media, metrics and stats keep their screens to themselves).
    /// </summary>
    public static List<ShortcutScreen> Screens(RoomConfig c, IEnumerable<(string SectionId, string Node, double Width, double Height)> modelScreens)
    {
        var result = new List<ShortcutScreen>();
        foreach (var (sectionId, node, w, h) in modelScreens)
        {
            var section = c.Sections.FirstOrDefault(s => s.Id == sectionId);
            if (section == null) continue;
            if (section.Objects.Any(o => SurfaceOf(o) == node && o.Type != "app")) continue;
            result.Add(new ShortcutScreen(sectionId, node, LabelFor(section, node), w, h));
        }
        return result;
    }

    /// <summary>"Development – main screen" for SCREEN_DEVELOPMENT_MAIN; the section's label for its only screen.</summary>
    public static string LabelFor(Section section, string node)
    {
        var rest = node.StartsWith("SCREEN_", StringComparison.OrdinalIgnoreCase) ? node[7..] : node;
        var prefix = section.Id.ToUpperInvariant();
        if (rest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) rest = rest[prefix.Length..].TrimStart('_');
        var label = string.IsNullOrEmpty(section.Label) ? section.Id : section.Label;
        return rest.Length == 0 ? label : $"{label} – {rest.Replace('_', ' ').ToLowerInvariant()} screen";
    }

    /// <summary>The shortcuts on a screen, in config order.</summary>
    public static List<Shortcut> Get(RoomConfig c, ShortcutScreen screen)
    {
        var section = c.Sections.FirstOrDefault(s => s.Id == screen.SectionId);
        if (section == null) return new();
        var list = new List<Shortcut>();
        foreach (var o in section.Objects.Where(o => o.Type == "app" && SurfaceOf(o) == screen.Surface))
        {
            var a = c.Actions.FirstOrDefault(x => x.Id == o.Action);
            if (a == null) continue;
            list.Add(new Shortcut(string.IsNullOrEmpty(o.Label) ? a.Label : o.Label, a.Type, a.Target, a.Args, a.Id));
        }
        return list;
    }

    /// <summary>
    /// Replaces the screen's shortcuts with these, in this order. An action with the same type, target and arguments
    /// is reused; otherwise a new one is added. Icon-only display carries over from the screen's current shortcuts
    /// (a new, empty screen shows icons only if it is very wide and low, like the command desk's).
    /// Returns each item's action id, in order.
    /// </summary>
    public static List<string> Set(RoomConfig c, ShortcutScreen screen, IReadOnlyList<Shortcut> items)
    {
        var section = c.Sections.FirstOrDefault(s => s.Id == screen.SectionId)
            ?? throw new ArgumentException($"no section '{screen.SectionId}'");
        var old = section.Objects.Where(o => o.Type == "app" && SurfaceOf(o) == screen.Surface).ToList();
        bool iconOnly = old.Count > 0
            ? old.Any(o => o.Props.TryGetValue("iconOnly", out var v) && v.ValueKind == JsonValueKind.True)
            : screen.Width / Math.Max(1e-6, screen.Height) > 5;
        int at = old.Count > 0 ? section.Objects.IndexOf(old[0]) : section.Objects.Count;
        var position = old.Count > 0 ? old[0].Position : new double[] { 0, 1, 0 };
        foreach (var o in old) section.Objects.Remove(o);

        var objectIds = new HashSet<string>(c.Sections.SelectMany(s => s.Objects).Select(o => o.Id), StringComparer.Ordinal);
        var created = new List<RoomObject>();
        var actionIds = new List<string>();
        foreach (var item in items)
        {
            if (!Types.Contains(item.Type)) throw new ArgumentException($"'{item.Label}': shortcuts cannot use action type '{item.Type}'");
            var action = EnsureAction(c, item);
            actionIds.Add(action.Id);
            var props = new Dictionary<string, JsonElement> { ["surface"] = JsonSerializer.SerializeToElement(screen.Surface) };
            if (iconOnly) props["iconOnly"] = JsonSerializer.SerializeToElement(true);
            var id = UniqueId(objectIds, $"{section.Id}-{Slug(item.Label)}");
            objectIds.Add(id);
            created.Add(new RoomObject
            {
                Id = id, Type = "app", Label = item.Label.Trim(), Position = (double[])position.Clone(),
                Action = action.Id, Props = props,
            });
        }
        section.Objects.InsertRange(Math.Min(at, section.Objects.Count), created);
        return actionIds;
    }

    /// <summary>The action with this type, target and arguments (the item's own first), added if there is none.</summary>
    internal static ActionDef EnsureAction(RoomConfig c, Shortcut item)
    {
        var action = FindAction(c, item);
        if (action != null) return action;
        action = new ActionDef
        {
            Id = UniqueId(c.Actions.Select(a => a.Id), PrefixFor(item.Type) + Slug(item.Label)),
            Type = item.Type, Target = item.Target.Trim(), Args = string.IsNullOrWhiteSpace(item.Args) ? null : item.Args.Trim(),
            Label = item.Label.Trim(),
        };
        c.Actions.Add(action);
        return action;
    }

    static ActionDef? FindAction(RoomConfig c, Shortcut item)
    {
        bool Same(ActionDef a) => a.Type == item.Type
            && string.Equals(a.Target?.Trim(), item.Target?.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Args ?? "", item.Args ?? "", StringComparison.Ordinal);
        if (item.ActionId != null && c.Actions.FirstOrDefault(a => a.Id == item.ActionId) is { } byId && Same(byId)) return byId;
        return c.Actions.FirstOrDefault(Same);
    }

    static string PrefixFor(string type) => type switch
    {
        ActionTypes.App => "app-", ActionTypes.Url => "web-", ActionTypes.Open => "open-",
        ActionTypes.Viewpoint => "goto-", ActionTypes.Lights => "lights-", ActionTypes.System => "system-", _ => "launch-",
    };

    internal static string? SurfaceOf(RoomObject o) =>
        o.Props.TryGetValue("surface", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;

    /// <summary>Lower-case letters and digits joined by single dashes ("SteelSeries GG" -> "steelseries-gg").</summary>
    public static string Slug(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in (text ?? "").Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            if (sb.Length >= 40) break;
        }
        var s = sb.ToString().Trim('-');
        return s.Length == 0 ? "shortcut" : s;
    }

    internal static string UniqueId(IEnumerable<string> taken, string wanted)
    {
        var set = new HashSet<string>(taken, StringComparer.Ordinal);
        if (!set.Contains(wanted)) return wanted;
        for (int i = 2; ; i++) if (!set.Contains($"{wanted}-{i}")) return $"{wanted}-{i}";
    }
}
