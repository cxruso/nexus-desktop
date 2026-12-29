using System.Runtime.CompilerServices;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Agents;

/// <summary>A scent as an ant notices it: how strong, how much stronger it gets nearby (both 0..1), and which way that is (radians).</summary>
public readonly record struct Scent(float Level, float Slope, float Uphill);

/// <summary>One <see cref="Scent"/> per scent field, indexed by <see cref="FieldId"/>.</summary>
[InlineArray(Count)]
public struct Scents
{
    public const int Count = (int)FieldId.Waste + 1;
    Scent _first;
}

/// <summary>
/// What one ant notices where it stands: nothing about the rest of the colony. The numbers are made fit for a network
/// (about 0..1); the directions are for the reflexes, a network only gets the strengths.
/// </summary>
public struct Senses
{
    /// <summary>In cells. Ants notice each other about this far away.</summary>
    public const float Reach = 5;
    /// <summary>This many ants within reach count as fully crowded.</summary>
    public const int Packed = 20;
    /// <summary>The scent strength that is noticed as 0.5: twice as much makes a difference when there is little, hardly when there is a lot.</summary>
    const float HalfScent = 1;

    public Scents Scents;
    /// <summary>0 at 10 °C, 1 at 40 °C.</summary>
    public float Temperature;
    public float Humidity, Light;
    /// <summary>0..1, see <see cref="Packed"/>.</summary>
    public float Crowding;
    public int AntsNear;
    public bool Underground, SoilNear;

    public static Senses Of(in Ant a, Enclosure e, SpatialHash ants)
    {
        var s = new Senses();
        for (int f = 0; f < Scents.Count; f++) s.Scents[f] = Smell(e, (FieldId)f, a.X, a.Y);
        s.Temperature = Math.Clamp((e.Read(FieldId.Temperature, a.X, a.Y) - 10) / 30, 0, 1);
        s.Humidity = Math.Clamp(e.Read(FieldId.Humidity, a.X, a.Y), 0, 1);
        s.Light = e.LightAt(a.X, a.Y);

        Span<int> near = stackalloc int[Packed + 1];                      // itself is one of them
        s.AntsNear = Math.Max(0, ants.Near(a.Enclosure, a.X, a.Y, Reach, near) - 1);
        s.Crowding = s.AntsNear / (float)Packed;

        int x = (int)a.X, y = (int)a.Y;
        s.Underground = e.MaterialAt(x, y) == Material.Dug;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++) s.SoilNear |= e.MaterialAt(x + dx, y + dy) == Material.Soil;
        return s;
    }

    static Scent Smell(Enclosure e, FieldId id, float x, float y)
    {
        if (!e.HasAny(id)) return default;
        float here = e.Read(id, x, y);
        // a wall smells of nothing, which must not be taken for "less that way"
        float At(float ax, float ay) => e.IsOpen(ax, ay) ? e.Read(id, ax, ay) : here;
        float dx = (At(x + 1, y) - At(x - 1, y)) / 2, dy = (At(x, y + 1) - At(x, y - 1)) / 2;
        float slope = MathF.Sqrt(dx * dx + dy * dy);
        return new(here / (here + HalfScent), Math.Min(1, slope / (here + HalfScent)), slope > 0 ? MathF.Atan2(dy, dx) : 0);
    }
}
