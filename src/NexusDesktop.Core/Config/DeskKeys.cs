using System.Text.Json;
using System.Text.RegularExpressions;

namespace NexusDesktop.Core.Config;

/// <summary>One physical key of the command desk, as the settings window edits it. Action null: the key does nothing.</summary>
public sealed record DeskKey(int Index, string Label, string? Symbol, Shortcut? Action);

/// <summary>
/// Reads and rewrites the command desk's keys (objects of type "key" with a props.key index, numbered left to right),
/// Phase 6, D52. The number of keys is the model's; this only changes what each one does, its name and its symbol
/// (a white-on-transparent PNG from the assets folder, normally the pack's icon-*.png).
/// </summary>
public static partial class DeskKeys
{
    /// <summary>Action types a key may use: everything a shortcut can, plus moving the view, the lights and the
    /// Shut Down dialog (D78).</summary>
    public static readonly string[] Types =
        { ActionTypes.App, ActionTypes.Launch, ActionTypes.Open, ActionTypes.Url, ActionTypes.Viewpoint, ActionTypes.Lights, ActionTypes.System };

    const string LightsSymbol = "icon-lights.png";

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,80}\\.png$")] private static partial Regex SymbolPattern();

    /// <summary>A plain file name in the assets folder (no folders, no "..").</summary>
    public static bool IsSymbolName(string? s) => s != null && SymbolPattern().IsMatch(s) && !s.Contains("..");

    static int? IndexOf(RoomObject o) =>
        o.Type == "key" && o.Props.TryGetValue("key", out var k) && k.ValueKind == JsonValueKind.Number && k.TryGetInt32(out var i) ? i : null;

    static List<(Section Section, RoomObject Obj, int Index)> All(RoomConfig c) =>
        c.Sections.SelectMany(s => s.Objects.Select(o => (s, o, IndexOf(o))))
            .Where(x => x.Item3 != null).Select(x => (x.s, x.o, x.Item3!.Value)).OrderBy(x => x.Item3).ToList();

    /// <summary>The keys in order, or an empty list if the room has none.</summary>
    public static List<DeskKey> Get(RoomConfig c)
    {
        var list = new List<DeskKey>();
        foreach (var (_, o, i) in All(c))
        {
            var a = o.Action == null ? null : c.Actions.FirstOrDefault(x => x.Id == o.Action);
            var label = o.Props.TryGetValue("short", out var sh) && sh.ValueKind == JsonValueKind.String ? sh.GetString()! : o.Label;
            var symbol = o.Props.TryGetValue("symbol", out var sy) && sy.ValueKind == JsonValueKind.String ? sy.GetString() : null;
            list.Add(new DeskKey(i, label, symbol, a == null ? null : new Shortcut(a.Label, a.Type, a.Target, a.Args, a.Id)));
        }
        return list;
    }

    /// <summary>Writes each key's name, symbol and action onto the key object with that index.</summary>
    public static void Set(RoomConfig c, IReadOnlyList<DeskKey> keys)
    {
        var existing = All(c);
        if (existing.Count == 0) throw new ArgumentException("this room has no desk keys");
        var section = existing[0].Section;
        var surface = ScreenShortcuts.SurfaceOf(existing[0].Obj);
        foreach (var k in keys)
        {
            if (k.Symbol != null && !IsSymbolName(k.Symbol)) throw new ArgumentException($"key {k.Index + 1}: '{k.Symbol}' is not a symbol file name");
            if (k.Action != null && !Types.Contains(k.Action.Type)) throw new ArgumentException($"key {k.Index + 1}: keys cannot use action type '{k.Action.Type}'");
            var label = (k.Label ?? "").Trim();
            if (label.Length is 0 or > 64) throw new ArgumentException($"key {k.Index + 1}: a name needs 1 to 64 characters");

            var o = existing.FirstOrDefault(x => x.Index == k.Index).Obj;
            if (o == null)
            {
                o = new RoomObject
                {
                    Id = ScreenShortcuts.UniqueId(c.Sections.SelectMany(s => s.Objects).Select(x => x.Id), "key-" + ScreenShortcuts.Slug(label)),
                    Type = "key", Position = (double[])existing[0].Obj.Position.Clone(),
                };
                if (surface != null) o.Props["surface"] = JsonSerializer.SerializeToElement(surface);
                o.Props["key"] = JsonSerializer.SerializeToElement(k.Index);
                section.Objects.Add(o);
            }
            o.Label = label;
            o.Props["short"] = JsonSerializer.SerializeToElement(label);
            if (k.Symbol != null) o.Props["symbol"] = JsonSerializer.SerializeToElement(k.Symbol);
            else o.Props.Remove("symbol");
            // the room's own drawn bulb is only a stand-in for the pack's lights icon
            if (k.Symbol != LightsSymbol) o.Props.Remove("fallbackSymbol");
            o.Action = k.Action == null ? null : ScreenShortcuts.EnsureAction(c, k.Action).Id;
        }
    }
}
