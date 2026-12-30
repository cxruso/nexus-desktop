using System.Runtime.InteropServices;
using System.Text.Json;
using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Viewer;

/// <summary>
/// One picture of an enclosure for the page: the length of the JSON, the JSON (its length a multiple of 4), then per ant
/// id, x, y, heading, caste + 256 * load + 65536 * behaviour (4 bytes each), then the cells' materials and the shown field, one byte per cell.
/// </summary>
static class Frame
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static byte[]? Take(ColonySim c, ColonyRunner runner, int enclosure, string? show, long selected)
    {
        var e = c.FindEnclosure(enclosure) ?? (c.Enclosures.Count > 0 ? c.Enclosures[0] : null);
        if (e == null) return null;
        int cells = e.Width * e.Height, count = 0;
        foreach (ref readonly var a in c.Ants) if (a.Enclosure == e.Id) count++;

        FieldId? field = Enum.TryParse<FieldId>(show, out var known) && Enum.IsDefined(known) ? known : null;
        bool light = show == "Light";
        var shown = new byte[field == null && !light ? 0 : cells];
        float low = 0, high = 0;
        if (field is { } f) (low, high) = Scale(e, f, shown);
        else if (light) { high = e.Climate.Light; for (int i = 0; i < cells; i++) shown[i] = (byte)(e.Daylight[i] * 255); }

        var info = JsonSerializer.SerializeToUtf8Bytes(new
        {
            c.Tick, c.Seconds, Seed = c.Seed.ToString(), Total = c.Ants.Length, Dug = c.SoilDug, c.Pace, c.Tally,
            Nature = c.Nature.TryGetValue(e.Id, out var nature) && nature != default,
            Sugar = Stored(c, FoodKind.Sugar), Protein = Stored(c, FoodKind.Protein),
            Speed = runner.Speed, runner.Paused, Measured = runner.MeasuredSpeed, runner.Notes,
            Enclosures = c.Enclosures.Select(x => x.Id), Enclosure = e.Id, e.Width, e.Height, e.Climate, Ants = count,
            Field = light ? show : field?.ToString(), Low = low, High = high,
            Food = c.Food.Where(x => x.Enclosure == e.Id).Select(x => new { x.Id, x.X, x.Y, Kind = x.Kind.ToString(), x.Loads, x.Stored }),
            Dishes = c.Dishes.Where(x => x.Enclosure == e.Id).Select(x => new { x.Id, x.X, x.Y, Level = Round(x.Sips / WaterDish.Full) }),
            // x, y, stage, how far it is (0..1), whether it is hungry
            Brood = c.Brood.ToArray().Where(x => x.Enclosure == e.Id).Select(x => new[] { Round(x.X), Round(x.Y), (int)x.Stage, Round((float)x.Grown), x.Hungry ? 1 : 0 }),
            Dead = c.Corpses.Where(x => x.Enclosure == e.Id).Select(x => new[] { Round(x.X), Round(x.Y), (int)x.Caste }),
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
            w.Write((int)a.Id); w.Write(a.X); w.Write(a.Y); w.Write(a.Heading); w.Write((int)a.Caste | (int)a.Carries << 8 | (int)a.Behaviour << 16);
        }
        w.Write(MemoryMarshal.AsBytes(e.Materials));
        w.Write(shown);
        w.Flush();
        return m.ToArray();
    }

    static int Stored(ColonySim c, FoodKind kind) => c.Food.Where(f => f.Stored && f.Kind == kind).Sum(f => f.Loads);
    static double Round(float v) => Math.Round(v, 2);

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
            var s = c.SensesOf(id)!.Value;
            var scents = new Dictionary<string, object>();
            for (int f = 0; f < Scents.Count; f++) if (!FieldRule.Of((FieldId)f).Climate) scents[((FieldId)f).ToString()] = new { s.Scents[f].Level, s.Scents[f].Slope, s.Scents[f].Uphill };
            var (what, why) = a.Thought.Explain();
            return new
            {
                What = what, Why = why,
                Before = c.Journal!.Of(id).Select(j => { var (w, y) = j.Thought.Explain(); return new { j.Tick, What = w, Why = y, j.X, j.Y }; }),
                a.Id, a.AgeHours, a.LifeHours, a.Energy, a.Water, a.Health, Protein = a.Caste == Caste.Queen ? a.Protein : (float?)null, Caste = a.Caste.ToString(), a.Enclosure, a.X, a.Y, a.Heading, a.Speed,
                Behaviour = a.Behaviour.ToString(), BehaviourSeconds = (c.Tick - a.BehaviourTick) * (double)ColonyClock.TickSeconds,
                a.WantHeading, Falling = !e.CanStand(a.X, a.Y),
                Carries = a.Carries.ToString(), a.Sips, Cutting = a.BusyUntil != 0, a.Eagerness, FoodNear = s.Food.Id != 0, WaterNear = s.Water.Id != 0, s.ThirstNear,
                s.AntsNear, s.Crowding, s.Temperature, s.Humidity, s.Light, s.Underground, s.SoilNear, Scents = scents,
            };
        }
        // an ant that has died while it was looked at: how it ended, and what it did before that
        var past = id == 0 ? [] : c.Journal!.Of(id).ToArray();
        if (past.Length > 0 && past[^1].Thought.Reason is Reason.DiedOld or Reason.Starved or Reason.DiedOfThirst)
        {
            var (what, why) = past[^1].Thought.Explain();
            return new
            {
                Dead = true, What = what, Why = why, Id = id, Caste = "Ant", past[^1].X, past[^1].Y,
                Before = past.Select(j => { var (w, y) = j.Thought.Explain(); return new { j.Tick, What = w, Why = y, j.X, j.Y }; }),
            };
        }
        return null;
    }
}
