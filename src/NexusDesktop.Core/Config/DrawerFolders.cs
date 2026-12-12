using System.Text.Json;

namespace NexusDesktop.Core.Config;

/// <summary>One drawer's link folder, as the settings window edits it.</summary>
public sealed record DrawerFolder(string ObjectId, string Name, List<Shortcut> Links);

/// <summary>
/// Link folders in the archive cabinet's drawers (Phase 6, D53): objects of type "drawer" whose props.node names the
/// drawer front in the section's model and whose props.links lists action ids. Clicking the drawer in the room opens
/// a list of the links by name; the label is the folder's name.
/// </summary>
public static class DrawerFolders
{
    public const string Type = "drawer";
    public const int MaxLinks = 30;

    /// <summary>The archive model's drawer fronts, top first.</summary>
    static readonly string[] ArchiveDrawerNodes =
        { "Closed Archive drawer front 3", "Closed Archive drawer front 2", "Closed Archive drawer front 1", "Closed Archive drawer front 0" };

    /// <summary>The default room's (empty) drawers: archive-drawer-1 (top) to -4.</summary>
    public static IEnumerable<RoomObject> DefaultDrawers() => ArchiveDrawerNodes.Select((node, i) => new RoomObject
    {
        Id = $"archive-drawer-{i + 1}", Type = Type, Label = "",
        Props = new()
        {
            ["node"] = JsonSerializer.SerializeToElement(node),
            ["links"] = JsonSerializer.SerializeToElement(Array.Empty<string>()),
        },
    });

    public static void Validate(RoomObject o, HashSet<string> actions, string where, List<string> e)
    {
        if (!o.Props.TryGetValue("node", out var n) || n.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(n.GetString()))
            e.Add($"{where}: a drawer needs props.node (the name of its part in the model)");
        if (!o.Props.TryGetValue("links", out var links)) return;
        if (links.ValueKind != JsonValueKind.Array) { e.Add($"{where}: props.links must be a list of action ids"); return; }
        if (links.GetArrayLength() > MaxLinks) e.Add($"{where}: at most {MaxLinks} links");
        foreach (var l in links.EnumerateArray())
            if (l.ValueKind != JsonValueKind.String || !actions.Contains(l.GetString()!)) e.Add($"{where}: unknown action '{l}' in props.links");
    }

    /// <summary>The drawers in config order (the default room lists them top first).</summary>
    public static List<DrawerFolder> Get(RoomConfig c)
    {
        var list = new List<DrawerFolder>();
        foreach (var o in c.Sections.SelectMany(s => s.Objects).Where(o => o.Type == Type))
        {
            var links = new List<Shortcut>();
            if (o.Props.TryGetValue("links", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var l in arr.EnumerateArray())
                    if (l.ValueKind == JsonValueKind.String && c.Actions.FirstOrDefault(a => a.Id == l.GetString()) is { } a)
                        links.Add(new Shortcut(a.Label, a.Type, a.Target, a.Args, a.Id));
            list.Add(new DrawerFolder(o.Id, o.Label ?? "", links));
        }
        return list;
    }

    /// <summary>
    /// Sets a drawer's folder name and links (in order). A link's name is its action's label, so a link that reuses an
    /// existing action (same address) gets a copy of that action when its name differs, leaving the original as it was.
    /// </summary>
    public static void Set(RoomConfig c, string objectId, string name, IReadOnlyList<Shortcut> links)
    {
        var o = c.Sections.SelectMany(s => s.Objects).FirstOrDefault(x => x.Id == objectId && x.Type == Type)
            ?? throw new ArgumentException($"no drawer '{objectId}'");
        name = (name ?? "").Trim();
        if (name.Length > 64) throw new ArgumentException("a folder name can have at most 64 characters");
        if (links.Count > MaxLinks) throw new ArgumentException($"a folder can hold at most {MaxLinks} links");
        var ids = new List<string>();
        foreach (var l in links)
        {
            if (!ScreenShortcuts.Types.Contains(l.Type)) throw new ArgumentException($"'{l.Label}': links cannot use action type '{l.Type}'");
            var label = (l.Label ?? "").Trim();
            if (label.Length is 0 or > 64) throw new ArgumentException("a link's name needs 1 to 64 characters");
            var a = ScreenShortcuts.EnsureAction(c, l with { Label = label });
            if (a.Label != label)
            {
                // the list shows the action's label: an existing action with another name gets a renamed twin
                var twin = c.Actions.FirstOrDefault(x => x.Type == a.Type && x.Target == a.Target && x.Args == a.Args && x.Label == label);
                if (twin == null)
                {
                    twin = new ActionDef
                    {
                        Id = ScreenShortcuts.UniqueId(c.Actions.Select(x => x.Id), a.Id + "-" + ScreenShortcuts.Slug(label)),
                        Type = a.Type, Target = a.Target, Args = a.Args, Label = label,
                    };
                    if (twin.Id.Length > 64) twin.Id = ScreenShortcuts.UniqueId(c.Actions.Select(x => x.Id), "link-" + ScreenShortcuts.Slug(label));
                    c.Actions.Add(twin);
                }
                a = twin;
            }
            ids.Add(a.Id);
        }
        o.Label = name;
        o.Props["links"] = JsonSerializer.SerializeToElement(ids);
    }
}
