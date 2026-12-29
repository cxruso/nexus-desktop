using System.Runtime.InteropServices;
using System.Text.Json;
using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Viewer;

/// <summary>
/// One picture of an enclosure for the page: the length of the JSON, the JSON (its length a multiple of 4), then per ant
/// id, x, y, heading, caste (4 bytes each), then the cells' materials and the shown field, one byte per cell.
/// </summary>
static class Frame
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static byte[]? Take(ColonySim c, ColonyRunner runner, int enclosure, FieldId? field, long selected)
    {
        var e = c.FindEnclosure(enclosure) ?? (c.Enclosures.Count > 0 ? c.Enclosures[0] : null);
        if (e == null) return null;
        int cells = e.Width * e.Height, count = 0;
        foreach (ref readonly var a in c.Ants) if (a.Enclosure == e.Id) count++;

        var shown = new byte[field == null ? 0 : cells];
        float low = 0, high = 0;
        if (field is { } f) (low, high) = Scale(e, f, shown);

        var info = JsonSerializer.SerializeToUtf8Bytes(new
        {
            c.Tick, c.Seconds, Seed = c.Seed.ToString(), Total = c.Ants.Length,
            Speed = runner.Speed, runner.Paused, Measured = runner.MeasuredSpeed, runner.Notes,
            Enclosures = c.Enclosures.Select(x => x.Id), Enclosure = e.Id, e.Width, e.Height, e.Climate, Ants = count,
            Field = field?.ToString(), Low = low, High = high,
            Food = c.Food.Where(x => x.Enclosure == e.Id).Select(x => new { x.Id, x.X, x.Y, Kind = x.Kind.ToString(), x.Loads }),
            Selected = Describe(c, selected),
        }, Json);

        var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        int padded = (info.Length + 3) / 4 * 4;
        w.Write(padded);
        w.Write(info);
        for (int i = info.Length; i < padded; i++) w.Write((byte)' ');
        foreach (ref readonly var a in c.Ants)
        {
            if (a.Enclosure != e.Id) continue;
            w.Write((int)a.Id); w.Write(a.X); w.Write(a.Y); w.Write(a.Heading); w.Write((int)a.Caste);
        }
        w.Write(MemoryMarshal.AsBytes(e.Materials));
        w.Write(shown);
        w.Flush();
        return m.ToArray();
    }

    /// <summary>The field as 0..255 between its lowest and highest value; for a scent the lowest is always 0.</summary>
    static (float Low, float High) Scale(Enclosure e, FieldId id, byte[] to)
    {
        var values = e.Field(id);
        bool climate = FieldRule.Of(id).Climate;
        float low = climate ? float.MaxValue : 0, high = climate ? float.MinValue : 0;
        for (int i = 0; i < values.Length; i++)
        {
            if (e.Materials[i] == Material.Glass) continue;
            low = MathF.Min(low, values[i]); high = MathF.Max(high, values[i]);
        }
        float range = high - low;
        if (range > 1e-6f)
            for (int i = 0; i < values.Length; i++) to[i] = (byte)Math.Clamp((values[i] - low) / range * 255, 0, 255);
        return (low, high);
    }

    static object? Describe(ColonySim c, long id)
    {
        foreach (ref readonly var a in c.Ants)
        {
            if (a.Id != id) continue;
            var e = c.FindEnclosure(a.Enclosure)!;
            float x = a.X, y = a.Y;
            int near = 0;
            foreach (ref readonly var b in c.Ants)
                if (b.Id != id && b.Enclosure == a.Enclosure && (b.X - x) * (b.X - x) + (b.Y - y) * (b.Y - y) <= 25) near++;
            return new
            {
                a.Id, Caste = a.Caste.ToString(), a.Enclosure, a.X, a.Y, a.Heading, a.Speed,
                AgeSeconds = (c.Tick - a.BornTick) * (double)ColonyClock.TickSeconds, Near = near,
                Here = Enum.GetValues<FieldId>().ToDictionary(f => f.ToString(), f => e.Read(f, x, y)),
            };
        }
        return null;
    }
}
