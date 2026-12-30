using System.Numerics;
using System.Runtime.CompilerServices;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Agents;

/// <summary>
/// A scent as an ant notices it: the strongest within reach, how much stronger that is than right here (both 0..1), and
/// which way it is (radians). A step beside a trail it still smells the trail.
/// </summary>
public readonly record struct Scent(float Level, float Slope, float Uphill);

/// <summary>
/// Something an ant smells, and that it can walk to: where it is, how far on foot (cells), and which point to head for now
/// to get there. Id 0: none.
/// </summary>
public readonly record struct FoodSense(long Id, float X, float Y, float Distance, FoodKind Kind = FoodKind.Sugar)
{
    public float NextX { get; init; }
    public float NextY { get; init; }
}

/// <summary>One <see cref="Scent"/> per scent field, indexed by <see cref="FieldId"/>; nothing for the climate fields.</summary>
[InlineArray(Count)]
public struct Scents
{
    public const int Count = (int)FieldId.WaterTrail + 1;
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
    /// <summary>In the nest smells carry further: the stores and those who need feeding are noticed from here.</summary>
    public const float NestReach = 16;
    /// <summary>The nearest stores; id 0 when there are none about.</summary>
    public FoodSense SugarPile, ProteinPile;
    public int SugarStored, ProteinStored;
    /// <summary>What it could eat: the stores in the nest, outside sugar it has found.</summary>
    public readonly FoodSense Meal => Underground ? SugarPile : Food.Kind == FoodKind.Sugar ? Food : default;
    /// <summary>The nearest hungry larva nobody else is seeing to, and a hungry queen with what she needs and could be brought. Id 0: none.</summary>
    public FoodSense Larva, Queen;
    /// <summary>A dish with water in it. The kind means nothing here.</summary>
    public FoodSense Water;
    /// <summary>The nearest who would take a sip, the queen before all others. Only for an ant with water; an ant's id, or minus a larva's.</summary>
    public FoodSense Thirsty;
    /// <summary>Soil next to it that it would dig, only felt by an ant that is out to dig: a cell; X 0 when there is none.</summary>
    public (int X, int Y) DigSpot;
    /// <summary>A resting nestmate next to it that is dusty, and one that has eaten far less than itself.</summary>
    public FoodSense Dusty, Hungrier;
    /// <summary>Brood close by that nobody has looked after lately.</summary>
    public FoodSense Neglected;
    /// <summary>A dead nestmate in the nest; its id is the ant's.</summary>
    public FoodSense Dead;
    /// <summary>Outside: others that were laid down here.</summary>
    public bool DeadHere;
    /// <summary>Brood that is not where it should be, see <see cref="Surroundings.Misplaced"/>; what it is while the ant carries it.</summary>
    public FoodSense Stray;
    public Stage Holds;
    /// <summary>Pupae lie close by.</summary>
    public bool PupaeHere;
    /// <summary>0..1, see <see cref="Enclosure.Room"/>; only felt by an ant with brood.</summary>
    public float Room;
    /// <summary>0..1: how many of the ants around it are thirsty; 1 if the queen is, or five larvae.</summary>
    public float ThirstNear;

    /// <summary>In the nest, where the queen is smelled.</summary>
    public readonly bool AtHome => Underground && Scents[(int)FieldId.BroodQueen].Level > 0.1f;

    public static Senses Of(in Ant a, Enclosure e, SpatialHash ants, Surroundings? around = null)
    {
        var s = new Senses();
        ulong reach = e.Reachable((int)a.X, (int)a.Y);
        for (int f = 0; f < Scents.Count; f++) if (!FieldRule.Of((FieldId)f).Climate && e.HasAny((FieldId)f)) s.Scents[f] = Smell(e.Field((FieldId)f), e.Width, a, reach);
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
        if (around == null) return s;
        if (a.Behaviour == Behaviour.Dig && a.Carries == Load.None && s.Underground && s.SoilNear) s.DigSpot = FeelForSoil(a, e, s, around);
        NoticeDeadAndBrood(ref s, a, e, around, reach);
        if (s.Underground && a.Carries == Load.None && a.Caste != Caste.Queen && a.Behaviour is Behaviour.Rest or Behaviour.Groom or Behaviour.ShareFood or Behaviour.CheckBrood)
            NoticeNeighbours(ref s, a, e, around, near[..(s.AntsNear + 1)], reach);
        if (around.Thirsty.Count > 0 && s.AntsNear > 0)
        {
            int dry = 0;
            foreach (int i in near[..(s.AntsNear + 1)]) if (i < around.Dry.Count) dry += around.Dry[i];
            s.ThirstNear = Math.Min(1, dry / (float)s.AntsNear);
        }
        // the larvae, noticed by whoever has time for them; five of them are as urgent as it gets
        if (s.Underground && a.Behaviour == Behaviour.Rest)
        {
            int larvae = 0;
            foreach (var t in around.Thirsty)
                if (t.Id < 0 && t.Enclosure == a.Enclosure && MathF.Abs(t.X - a.X) <= Reach && MathF.Abs(t.Y - a.Y) <= Reach) larvae++;
            s.ThirstNear = Math.Max(s.ThirstNear, Math.Min(1, larvae / 5f));
        }
        foreach (var d in around.Dishes)
        {
            float far = MathF.Sqrt((d.X - a.X) * (d.X - a.X) + (d.Y - a.Y) * (d.Y - a.Y));
            if (d.Enclosure == a.Enclosure && d.Sips >= 1 && far <= FoodReach && (s.Water.Id == 0 || far < s.Water.Distance)
                && OnFoot(a, e, d.X, d.Y, ref far) && far <= 2 * FoodReach) s.Water = Way(a, e, new(d.Id, d.X, d.Y, far), reach);
        }
        if (a.Carries == Load.Water && s.Underground)
        {
            foreach (var (id, enclosure, tx, ty, queen) in around.Thirsty)
            {
                float far = MathF.Sqrt((tx - a.X) * (tx - a.X) + (ty - a.Y) * (ty - a.Y));
                if (enclosure != a.Enclosure || id == a.Id || far > NestReach || (!queen && s.Thirsty.Id != 0 && far >= s.Thirsty.Distance) || !OnFoot(a, e, tx, ty, ref far)) continue;
                s.Thirsty = new(id, tx, ty, far);
                if (queen) break;
            }
            s.Thirsty = Way(a, e, s.Thirsty, reach);
        }

        bool chosen = false;
        foreach (var f in around.Food)
        {
            if (f.Enclosure != a.Enclosure) continue;
            float fx = f.X - a.X, fy = f.Y - a.Y, far = MathF.Sqrt(fx * fx + fy * fy);
            if (f.Stored)
            {
                s.PileNear |= far <= PileReach && a.Carries == (f.Kind == FoodKind.Sugar ? Load.Sugar : Load.Protein);
                if (!s.Underground || far > NestReach || !OnFoot(a, e, f.X, f.Y, ref far)) continue;
                ref var pile = ref f.Kind == FoodKind.Sugar ? ref s.SugarPile : ref s.ProteinPile;
                if (f.Kind == FoodKind.Sugar) s.SugarStored += f.Loads; else s.ProteinStored += f.Loads;
                if (pile.Id == 0 || far < pile.Distance) pile = new(f.Id, f.X, f.Y, far, f.Kind);
                continue;
            }
            if (far > FoodReach || chosen || !OnFoot(a, e, f.X, f.Y, ref far) || far > 2 * FoodReach) continue;
            if (f.Id == a.Target) { s.Food = new(f.Id, f.X, f.Y, far, f.Kind); chosen = true; continue; }     // it sticks to its choice
            if (s.Food.Id != 0 && far >= s.Food.Distance) continue;
            if (around.Claims.GetValueOrDefault(f.Id) >= Math.Min(f.Loads, FoodItem.Places)) continue;
            s.Food = new(f.Id, f.X, f.Y, far, f.Kind);
        }
        s.Food = Way(a, e, s.Food, reach);
        s.SugarPile = Way(a, e, s.SugarPile, reach);
        s.ProteinPile = Way(a, e, s.ProteinPile, reach);
        if (!s.Underground || a.Caste is Caste.Soldier or Caste.Queen) return s;
        foreach (var (id, enclosure, bx, by) in around.HungryLarvae)
        {
            float far = MathF.Sqrt((bx - a.X) * (bx - a.X) + (by - a.Y) * (by - a.Y));
            if (enclosure != a.Enclosure || far > NestReach || (id != a.Tends && s.Larva.Id != 0 && far >= s.Larva.Distance) || !OnFoot(a, e, bx, by, ref far)) continue;
            if (id == a.Tends) { s.Larva = new(id, bx, by, far); break; }
            if ((s.Larva.Id == 0 || far < s.Larva.Distance) && around.Tended.GetValueOrDefault(id) == 0) s.Larva = new(id, bx, by, far);
        }
        foreach (var (id, enclosure, qx, qy, needs) in around.HungryQueens)
        {
            float far = MathF.Sqrt((qx - a.X) * (qx - a.X) + (qy - a.Y) * (qy - a.Y));
            if (enclosure != a.Enclosure || far > NestReach || (a.Tends != -id && around.Tended.GetValueOrDefault(-id) >= 3) || !OnFoot(a, e, qx, qy, ref far)) continue;
            // only what it has or could fetch: lacking one thing must not keep her from the other
            if (a.Carries is Load.SugarBite or Load.ProteinBite ? needs == FoodKind.Sugar != (a.Carries == Load.SugarBite) : (needs == FoodKind.Sugar ? s.SugarPile : s.ProteinPile).Id == 0) continue;
            s.Queen = new(id, qx, qy, far, needs);
            break;
        }
        s.Larva = Way(a, e, s.Larva, reach);
        s.Queen = Way(a, e, s.Queen, reach);
        return s;
    }

    static void NoticeNeighbours(ref Senses s, in Ant a, Enclosure e, Surroundings around, ReadOnlySpan<int> near, ulong reach)
    {
        foreach (int i in near)
        {
            if (i >= around.Ants.Count) continue;
            var other = around.Ants[i];
            if (other.Id == a.Id || !other.Rests) continue;
            float far = MathF.Sqrt((other.X - a.X) * (other.X - a.X) + (other.Y - a.Y) * (other.Y - a.Y));
            // it sticks to the one it is at; they are so close that there is no way to look for
            bool mine = a.Fetches == other.Id;
            if (a.Behaviour is Behaviour.Rest or Behaviour.Groom && other.Dust > (mine ? 0.02f : 0.12f) && (s.Dusty.Id == 0 || mine || far < s.Dusty.Distance) && (s.Dusty.Id == 0 || s.Dusty.Id != a.Fetches))
                s.Dusty = new(other.Id, other.X, other.Y, far) { NextX = other.X, NextY = other.Y };
            if (a.Behaviour is Behaviour.Rest or Behaviour.ShareFood && a.Energy - other.Energy > Life.SharesFrom && (s.Hungrier.Id == 0 || far < s.Hungrier.Distance))
                s.Hungrier = new(other.Id, other.X, other.Y, far) { NextX = other.X, NextY = other.Y };
        }
        if (a.Behaviour is not (Behaviour.Rest or Behaviour.CheckBrood)) return;
        foreach (var b in around.Neglected) Nearest(ref s.Neglected, a, e, around, b.Id, b.Id, b.Enclosure, b.X, b.Y);
        s.Neglected = Way(a, e, s.Neglected, reach);
    }

    static void NoticeDeadAndBrood(ref Senses s, in Ant a, Enclosure e, Surroundings around, ulong reach)
    {
        if (a.Caste is not (Caste.Worker or Caste.Major)) return;
        if (a.Carries == Load.Corpse)
        {
            if (!s.Underground) foreach (var d in around.Dead) s.DeadHere |= d.Enclosure == a.Enclosure && !d.InNest && MathF.Abs(d.X - a.X) < 5 && MathF.Abs(d.Y - a.Y) < 5;
            return;
        }
        if (a.Carries == Load.Brood)
        {
            s.Holds = around.Held.GetValueOrDefault(a.Id);
            s.Room = e.Room((int)a.X, (int)a.Y);
            if (s.Holds == Stage.Pupa) foreach (var p in around.Pupae) s.PupaeHere |= p.Enclosure == a.Enclosure && MathF.Abs(p.X - a.X) < 4 && MathF.Abs(p.Y - a.Y) < 4;
            return;
        }
        // only who has nothing to do looks about for them, and who is already on its way
        if (!s.Underground || a.Carries != Load.None || a.Behaviour is not (Behaviour.Rest or Behaviour.ClearDead or Behaviour.MoveBrood)) return;
        if (a.Behaviour != Behaviour.MoveBrood)
            foreach (var d in around.Dead)
                if (d.InNest) Nearest(ref s.Dead, a, e, around, d.Id, -d.Id, d.Enclosure, d.X, d.Y);
        if (a.Behaviour != Behaviour.ClearDead)
            foreach (var b in around.Misplaced) Nearest(ref s.Stray, a, e, around, b.Id, b.Id, b.Enclosure, b.X, b.Y);
        s.Dead = Way(a, e, s.Dead, reach);
        s.Stray = Way(a, e, s.Stray, reach);
    }

    /// <summary>The nearest that nobody else goes for, or the one it goes for itself.</summary>
    static void Nearest(ref FoodSense best, in Ant a, Enclosure e, Surroundings around, long id, long key, int enclosure, float x, float y)
    {
        float far = MathF.Sqrt((x - a.X) * (x - a.X) + (y - a.Y) * (y - a.Y));
        bool mine = a.Fetches == key;
        if (enclosure != a.Enclosure || far > NestReach || (best.Id != 0 && !mine && far >= best.Distance) || (!mine && around.Fetched.Contains(key))) return;
        if (a.Fetches != 0 && !mine) return;
        if (OnFoot(a, e, x, y, ref far)) best = new(id, x, y, far);
    }

    /// <summary>The soil beside it that carries the tunnel on, and rather what sticks out than a new dent.</summary>
    static (int X, int Y) FeelForSoil(in Ant a, Enclosure e, in Senses s, Surroundings around)
    {
        int x = (int)a.X, y = (int)a.Y;
        float best = float.MinValue, hx = MathF.Cos(a.Heading), hy = MathF.Sin(a.Heading);
        var spot = (0, 0);
        bool starts = s.Scents[(int)FieldId.Digging].Level < 0.05f;
        ReadOnlySpan<(int, int)> sides = [(1, 0), (-1, 0), (0, 1), (0, -1)];
        foreach (var (dx, dy) in sides)
        {
            // no new tunnels down from a floor, and never the floor from under what lies on it
            if (e.MaterialAt(x + dx, y + dy) != Material.Soil || (dy == 1 && (starts || around.LiesNear(a.Enclosure, x, y)))) continue;
            var (ox, oy) = e.Onward(x + dx, y + dy);
            float score = 0.4f * (dx * hx + dy * hy) + dx * ox + dy * oy + 0.05f * dy + 0.3f * e.OpenBeside(x + dx, y + dy);
            if (score > best && e.WouldDig(x + dx, y + dy, starts)) { best = score; spot = (x + dx, y + dy); }
        }
        return spot;
    }

    /// <summary>Whether there is a way there on foot; if so <paramref name="far"/> becomes how long it is, when that is more.</summary>
    static bool OnFoot(in Ant a, Enclosure e, float x, float y, ref float far)
    {
        int steps = e.Ways.Steps((int)a.X, (int)a.Y, (int)x, (int)y);
        if (steps > 1) far = MathF.Max(far, steps);
        return steps >= 0;
    }

    static FoodSense Way(in Ant a, Enclosure e, in FoodSense to, ulong reach)
    {
        if (to.Id == 0) return to;
        var (x, y) = e.Ways.Next(a.X, a.Y, to.X, to.Y, reach);
        return to with { NextX = x, NextY = y };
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
