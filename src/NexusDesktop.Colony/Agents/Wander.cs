using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Agents;

/// <summary>
/// STAND-IN until the movement step: ants stroll about and leave a little home scent. It only gives the rest something
/// to work on (positions that change, a scent that spreads, random numbers being drawn). The rule-based ants replace it.
/// </summary>
static class Wander
{
    const float MaxSpeed = 6, Turn = 0.6f, HomeScent = 0.05f;

    public static void Decide(ref Ant a)
    {
        a.Heading = Wrap(a.Heading + a.Rng.Range(-Turn, Turn));
        a.Speed = a.Rng.Range(0.5f, 1) * MaxSpeed;
    }

    /// <summary>One tick forward: slides along walls, turns to a random side when it can't. Never moves a whole cell at once.</summary>
    public static void Move(ref Ant a, Enclosure e)
    {
        float step = a.Speed * ColonyClock.TickSeconds;
        float x = a.X + MathF.Cos(a.Heading) * step, y = a.Y + MathF.Sin(a.Heading) * step;
        if (e.IsOpen(x, y)) { a.X = x; a.Y = y; }
        else if (e.IsOpen(x, a.Y)) a.X = x;
        else if (e.IsOpen(a.X, y)) a.Y = y;
        else a.Heading = Wrap(a.Heading + a.Rng.Range(MathF.PI / 2, MathF.PI * 1.5f));
    }

    public static void Mark(in Ant a, Enclosure e) => e.Deposit(FieldId.Home, a.X, a.Y, HomeScent);

    static float Wrap(float r) => r >= MathF.Tau ? r - MathF.Tau : r < 0 ? r + MathF.Tau : r;
}
