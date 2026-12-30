using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Agents;

/// <summary>
/// The reflexes of walking. A decision only says where to and how fast (the first four); every tick
/// <see cref="Act"/> then turns, walks, and gets round whatever is in the way. Nothing here is ever learned.
/// </summary>
public static class Motor
{
    /// <summary>Radians per tick: an ant turns right round in about half a second.</summary>
    const float Turn = 0.35f;
    /// <summary>Cells per tick when it has lost its footing.</summary>
    const float Fall = 0.5f;
    /// <summary>How much an exploring ant changes its mind about the direction, at most, per decision.</summary>
    const float Drift = 0.45f;
    static readonly float[] Detours = { 0.4f, 0.8f, 1.2f, MathF.PI / 2, 2, 2.4f, 2.8f, MathF.PI };

    /// <summary>Cells per second.</summary>
    public static float TopSpeed(Caste c) => c switch { Caste.Queen => 3, Caste.Major => 4.5f, Caste.Soldier => 5, _ => 6 };

    // --- what a decision can ask for ---

    public static void Rest(ref Ant a) => a.WantSpeed = 0;

    /// <summary>On in roughly the same direction, never quite straight. <paramref name="drift"/> 1 is a stroll, less is straighter.</summary>
    public static void Explore(ref Ant a, float drift = 1)
    {
        a.WantHeading = Wrap(a.WantHeading + a.Rng.Range(-Drift, Drift) * drift);
        a.WantSpeed = a.Rng.Range(0.6f, 1) * TopSpeed(a.Caste);
    }

    /// <summary>
    /// Towards where a scent is stronger, or roughly away from it. <paramref name="keenness"/> 0..1 is how closely: the rest is
    /// exploring. Where there is no slope to follow it only explores.
    /// </summary>
    public static void Follow(ref Ant a, in Scent scent, float keenness, bool away = false)
    {
        Explore(ref a);
        if (scent.Slope <= 0) return;                                     // at the top: away means anywhere
        float to = away ? scent.Uphill + MathF.PI : scent.Uphill;
        a.WantHeading = Wrap(a.WantHeading + Math.Clamp(keenness, 0, 1) * Between(a.WantHeading, to));
    }

    /// <summary>Roughly in a direction, for when it knows where something is but not the way there.</summary>
    public static void Head(ref Ant a, float direction, float keenness)
    {
        Explore(ref a);
        a.WantHeading = Wrap(a.WantHeading + Math.Clamp(keenness, 0, 1) * Between(a.WantHeading, direction));
    }

    /// <summary>To something it smells, round what is in between.</summary>
    public static void GoTo(ref Ant a, in FoodSense to)
    {
        GoTo(ref a, to.NextX, to.NextY);
        if (to.Distance > 2) a.WantSpeed = TopSpeed(a.Caste);
    }

    /// <summary>Straight to a point it can sense, slowing down on arrival. It gets round small things, not out of a maze.</summary>
    public static void GoTo(ref Ant a, float x, float y)
    {
        float dx = x - a.X, dy = y - a.Y, far = MathF.Sqrt(dx * dx + dy * dy);
        if (far < 0.3f) { a.WantSpeed = 0; return; }
        a.WantHeading = Wrap(MathF.Atan2(dy, dx));
        a.WantSpeed = TopSpeed(a.Caste) * Math.Min(1, far / 2);
    }

    // --- every tick ---

    public static void Act(ref Ant a, Enclosure e)
    {
        if (!e.CanStand(a.X, a.Y))
        {
            a.Speed = 0;
            if (e.IsOpen(a.X, a.Y + Fall)) a.Y += Fall;                   // whatever stops the fall is a foothold
            return;
        }
        if (a.WantSpeed <= 0) { a.Speed = 0; return; }

        float free = FreeWay(a, e);
        // unless it is going to a certain spot it takes the new direction for its own, or it would press on along the wall for ever
        if (a.Target == 0) a.WantHeading = free;
        float turn = Between(a.Heading, free);
        a.Heading = Wrap(a.Heading + Math.Clamp(turn, -Turn, Turn));
        a.Speed = a.WantSpeed * Math.Max(0.15f, MathF.Cos(turn));         // slower in a sharp turn

        float step = a.Speed * ColonyClock.TickSeconds;
        float x = a.X + MathF.Cos(a.Heading) * step, y = a.Y + MathF.Sin(a.Heading) * step;
        if (e.CanStand(x, y)) { a.X = x; a.Y = y; }
        else if (e.CanStand(x, a.Y)) a.X = x;
        else if (e.CanStand(a.X, y)) a.Y = y;
    }

    /// <summary>
    /// The direction nearest to the wanted one with room to walk. It looks to the side it already faces first, so it
    /// doesn't dither between left and right.
    /// </summary>
    static float FreeWay(in Ant a, Enclosure e)
    {
        if (IsFree(a, e, a.WantHeading)) return a.WantHeading;
        float side = Between(a.WantHeading, a.Heading) >= 0 ? 1 : -1;
        foreach (var d in Detours)
        {
            float first = Wrap(a.WantHeading + side * d), second = Wrap(a.WantHeading - side * d);
            if (IsFree(a, e, first)) return first;
            if (IsFree(a, e, second)) return second;
        }
        return a.WantHeading;
    }

    static bool IsFree(in Ant a, Enclosure e, float heading)
    {
        float c = MathF.Cos(heading), s = MathF.Sin(heading);
        return e.CanStand(a.X + c * 0.6f, a.Y + s * 0.6f) && e.CanStand(a.X + c * 1.4f, a.Y + s * 1.4f);
    }

    /// <summary>The turn from one direction to another, -π to π.</summary>
    public static float Between(float from, float to) => MathF.IEEERemainder(to - from, MathF.Tau);

    static float Wrap(float r) { r %= MathF.Tau; return r < 0 ? r + MathF.Tau : r; }
}
