using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusDesktop.Core.SkyEvents;

/// <summary>
/// sky-events.json in the app's data folder: the natural counter, the next gap, the generator state, the running
/// event and a short history. Written atomically; a missing or damaged file starts fresh (logged), it never stops the
/// room. Like the light mode, it is kept by the host: the page's storage goes when the browser shuts down.
/// </summary>
public static class SkyEventStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static SkyEventState Load(string path, uint freshSeed, DateTime nowUtc, out string? problem)
    {
        problem = null;
        try
        {
            if (!File.Exists(path)) return SkyEventEngine.Fresh(freshSeed, nowUtc);
            var s = JsonSerializer.Deserialize<SkyEventState>(File.ReadAllText(path), Json);
            problem = s == null ? "empty" : Check(s);
            if (problem == null)
            {
                s = s! with { History = s!.History ?? Array.Empty<SkyEventHistoryEntry>() };
                // an event from another generator version would not look the same any more: drop it, keep the counter
                if (s.Current is { } c && c.GeneratorVersion != SkyEventEngine.GeneratorVersion) { problem = $"event {c.Id} from generator v{c.GeneratorVersion} dropped"; s = s with { Current = null }; }
                return s;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            problem = ex.Message;
        }
        return SkyEventEngine.Fresh(freshSeed, nowUtc);
    }

    public static void Save(string path, SkyEventState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, Json));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Null if the loaded state is usable; otherwise what is wrong with it.</summary>
    public static string? Check(SkyEventState s)
    {
        if (!double.IsFinite(s.VisibleSinceLast) || s.VisibleSinceLast < 0) return "bad visibleSinceLast";
        if ((s.GapMinHours == null) != (s.GapMaxHours == null)) return "only one end of the gap range";
        double lo = s.GapMinHours ?? SkyEventEngine.MinGap / 3600, hi = s.GapMaxHours ?? SkyEventEngine.MaxGap / 3600;
        if (!SkyEventEngine.ValidGap(lo, hi)) return "bad gap range";
        if (!(s.NextGap >= lo * 3600 - 1e-6 && s.NextGap <= hi * 3600 + 1e-6)) return FormattableString.Invariant($"nextGap outside {lo}-{hi} h");
        if (s.NextId < 1) return "bad nextId";
        if (s.Current is { } c)
        {
            if (c.Kind != SkyEventEngine.KindTde) return $"unknown event kind '{c.Kind}'";
            if (c.Seed <= 0 || !double.IsFinite(c.Tau) || c.Tau < 0 || !(c.Rate >= SkyEventEngine.MinRate && c.Rate <= SkyEventEngine.MaxRate)) return "bad current event";
            if (c.Options == null || !c.Options.IsValid) return "bad event options";
            if (c.End is double e && (!(e > 0) || e > SkyEventEngine.MaxEnd)) return "bad event end";
        }
        return null;
    }
}
