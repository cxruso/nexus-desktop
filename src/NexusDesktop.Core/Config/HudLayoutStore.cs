using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusDesktop.Core.Config;

/// <summary>
/// Where one window hologram sits on the glass (D54): an angle range in degrees from straight ahead (+ = to the left),
/// heights in metres, and whether it is folded up to its title line.
/// </summary>
public sealed record HudPanel(double From, double To, double Bottom, double Top, bool Collapsed);

/// <summary>
/// The window holograms' layout, as the user dragged, resized and folded them in the room; remembered across restarts
/// in hud-layout.json in the app's data folder (kept by the host, like the light mode). The page sends a panel's new
/// state; anything outside the window or too small is refused.
/// </summary>
public sealed class HudLayoutStore
{
    public static readonly string[] PanelIds = { "discord", "twitch" };
    public const double MaxAngle = 42, MinWidth = 6, Sill = 0.95, Head = 3.05, MinHeight = 0.1;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.Strict,
    };

    readonly string _path;
    readonly Dictionary<string, HudPanel> _panels = new();

    public HudLayoutStore(string path)
    {
        _path = path;
        try
        {
            if (!File.Exists(path)) return;
            var saved = JsonSerializer.Deserialize<Dictionary<string, HudPanel>>(File.ReadAllText(path), Json);
            if (saved == null) return;
            foreach (var (id, p) in saved)
                if (Array.IndexOf(PanelIds, id) >= 0 && p != null && IsValid(p)) _panels[id] = p;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Logging.Log.Warn($"hud layout not read ({ex.Message}); using the default places");
        }
    }

    public IReadOnlyDictionary<string, HudPanel> Panels => _panels;

    public static bool IsValid(HudPanel p) =>
        double.IsFinite(p.From) && double.IsFinite(p.To) && double.IsFinite(p.Bottom) && double.IsFinite(p.Top)
        && p.From >= -MaxAngle && p.To <= MaxAngle && p.To - p.From >= MinWidth
        && p.Bottom >= Sill && p.Top <= Head && p.Top - p.Bottom >= MinHeight;

    /// <summary>Sets and saves one panel; false (nothing changed) for an unknown panel, a bad layout or the current one.</summary>
    public bool Set(string id, HudPanel p)
    {
        if (Array.IndexOf(PanelIds, id) < 0 || !IsValid(p)) return false;
        if (_panels.TryGetValue(id, out var old) && old == p) return false;
        _panels[id] = p;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, ToJson(indented: true));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logging.Log.Warn($"hud layout not saved: {ex.Message}"); }
        return true;
    }

    /// <summary>{"discord":{"from":…,"to":…,"bottom":…,"top":…,"collapsed":…},…}; only panels the user has moved.</summary>
    public string ToJson(bool indented = false) =>
        JsonSerializer.Serialize(_panels, indented ? Json : new JsonSerializerOptions(Json) { WriteIndented = false });
}
