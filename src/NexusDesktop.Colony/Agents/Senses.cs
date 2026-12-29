using System.Numerics;
using System.Runtime.CompilerServices;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Agents;

/// <summary>
/// A scent as an ant notices it: the strongest within reach, how much stronger that is than right here (both 0..1), and
/// which way it is (radians). A step beside a trail it still smells the trail.
/// </summary>
public readonly record struct Scent(float Level, float Slope, float Uphill);

/// <summary>Food an ant smells: how far (cells) and which way. Id 0: none.</summary>
public readonly record struct FoodSense(long Id, float X, float Y, float Distance);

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
    /// <summary>How fresh the air is: 1 in the open, staler the deeper in the nest. Its way up is the way out.</summary>
    public Scent Air;
    /// <summary>0 at 10 °C, 1 at 40 °C.</summary>
    public float Temperature;
    public float Humidity, Light;
    /// <summary>0..1, see <see cref="Packed"/>.</summary>
    public float Crowding;
    public int AntsNear;
    public bool Underground, SoilNear;
    /// <summary>The nearest food within <see cref="FoodReach"/> that still has a place free, or that it is already going to.</summary>
    public FoodSense Food;
    public const float FoodReach = 8;
    /// <summary>A pile of what it carries is close enough to add to.</summary>
    public bool PileNear;
    public const float PileReach = 4;

    /// <summary>In the nest, where the queen is smelled.</summary>
    public readonly bool AtHome => Underground && Scents[(int)FieldId.BroodQueen].Level > 0.1f;

    public static Senses Of(in Ant a, Enclosure e, SpatialHash ants, IReadOnlyList<FoodItem>? food = null, IReadOnlyDictionary<long, int>? claims = null)
    {
        var s = new Senses();
        ulong reach = e.Reachable((int)a.X, (int)a.Y);
        for (int f = 0; f < Scents.Count; f++) if (e.HasAny((FieldId)f)) s.Scents[f] = Smell(e.Field((FieldId)f), e.Width, a, reach);
        if (e.MaterialAt((int)a.X, (int)a.Y) != Material.Dug) s.Air = new(1, 0, 0);
        else
        {
            // the share of light says how far the opening is, by the way air takes too
            var air = Smell(e.Daylight, e.Width, a, reach);
            s.Air = air with { Level = MathF.Pow(e.Daylight[(int)a.Y * e.Width + (int)a.X], 0.15f) };
        }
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
        if (food != null)
            foreach (var f in food)
            {
                if (f.Enclosure != a.Enclosure) continue;
                float fx = f.X - a.X, fy = f.Y - a.Y, far = MathF.Sqrt(fx * fx + fy * fy);
                if (f.Stored)
                {
                    s.PileNear |= far <= PileReach && a.Carries == (f.Kind == FoodKind.Sugar ? Load.Sugar : Load.Protein);
                    continue;
                }
                if (far > FoodReach) continue;
                if (f.Id == a.Target) { s.Food = new(f.Id, f.X, f.Y, far); break; }     // it sticks to its choice
                if (s.Food.Id != 0 && far >= s.Food.Distance) continue;
                if (claims != null && claims.GetValueOrDefault(f.Id) >= Math.Min(f.Loads, FoodItem.Places)) continue;
                s.Food = new(f.Id, f.X, f.Y, far);
            }
        return s;
    }

    /// <summary>
    /// Which of the cells in reach smells strongest. Those ahead count a touch more, so that on a trail that is almost level an
    /// ant keeps its direction. Cells it can't stand in are never among them: a wall smells of nothing, which must not be
    /// taken for "less that way".
    /// </summary>
    static Scent Smell(ReadOnlySpan<float> field, int width, in Ant a, ulong reach)
    {
        int x = (int)a.X, y = (int)a.Y, middle = y * width + x;
        float here = field[middle], best = here, bestScore = here, hx = MathF.Cos(a.Heading), hy = MathF.Sin(a.Heading);
        int toX = 0, toY = 0;
        for (ulong left = reach & ~(1UL << 27); left != 0; left &= left - 1)
        {
            int bit = BitOperations.TrailingZeroCount(left), dx = (bit & 7) - 3, dy = (bit >> 3) - 3;
            float there = field[middle + dy * width + dx];
            if (there * (1 + Ahead) <= bestScore) continue;
            var (ux, uy) = Directions[bit];
            float score = there * (1 + Ahead * (ux * hx + uy * hy));
            if (score > bestScore) { bestScore = score; best = there; toX = dx; toY = dy; }
        }
        float slope = best > here ? (best - here) / best : 0;
        return new(best / (best + HalfScent), slope, slope > 0 ? MathF.Atan2(y + toY + 0.5f - a.Y, x + toX + 0.5f - a.X) : 0);
    }

    const float Ahead = 0.02f;
    /// <summary>For every bit of <see cref="Enclosure.Reachable"/> the direction it is in, as a vector of length 1.</summary>
    static readonly (float X, float Y)[] Directions = Enumerable.Range(0, 64).Select(bit =>
    {
        float dx = (bit & 7) - 3, dy = (bit >> 3) - 3, far = MathF.Max(1, MathF.Sqrt(dx * dx + dy * dy));
        return (dx / far, dy / far);
    }).ToArray();
}
