using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Agents;

/// <summary>
/// STAND-IN until the rule-based ants: explore for a while, rest for a while. The queen mostly rests. It decides
/// nothing by what it senses yet; it is here so the senses and reflexes are used and can be watched.
/// </summary>
static class Stroll
{
    const float HomeScent = 0.05f;

    public static void Decide(ref Ant a, in Senses senses, long tick)
    {
        // the chance per decision; so a spell lasts 1/chance decisions on average, five a second
        bool resting = a.Behaviour == Behaviour.Rest;
        float chance = a.Caste == Caste.Queen ? (resting ? 1 / 600f : 1 / 25f) : resting ? 1 / 30f : 1 / 150f;
        if (a.Rng.NextFloat() < chance)
        {
            a.Behaviour = resting ? Behaviour.Explore : Behaviour.Rest;
            a.BehaviourTick = tick;
        }
        if (a.Behaviour == Behaviour.Rest) Motor.Rest(ref a); else Motor.Explore(ref a);
    }

    public static void Mark(in Ant a, Enclosure e) => e.Deposit(FieldId.Home, a.X, a.Y, HomeScent);
}
