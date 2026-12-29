using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Agents;

/// <summary>What an ant wants to do with its jaws. The world decides whether it can.</summary>
public enum AntAct { None, Claim, Cut, Store }

/// <summary>
/// The hand-written ants: they decide by simple rules, from what they sense and nothing else. They show that the world
/// lets a colony work at all, are what networks must beat, and later their teacher.
/// </summary>
public static class RuleAnts
{
    const int Second = ColonyClock.TicksPerSecond;

    public static AntAct Decide(ref Ant a, in Senses s, long tick) => a.Caste switch
    {
        Caste.Queen => Queen(ref a, s, tick),
        Caste.Soldier => Soldier(ref a, s, tick),
        _ => Worker(ref a, s, tick),
    };

    static AntAct Worker(ref Ant a, in Senses s, long tick)
    {
        ref readonly var trail = ref s.Scents[(int)FieldId.FoodTrail];
        ref readonly var home = ref s.Scents[(int)FieldId.Home];
        bool trusts = tick >= a.IgnoresUntil;

        if (a.Carries != Load.None)
        {
            Start(ref a, Behaviour.Forage, tick);
            GoHome(ref a, s, 0.85f);
            // to a pile of the same, or sooner or later it starts one
            if (!s.AtHome || (!s.PileNear && a.Rng.NextFloat() > 0.004f)) return AntAct.None;
            // unloaded and straight back out, if it knows that there is more
            Start(ref a, a.FoodMark > 0 ? Behaviour.FollowTrail : Behaviour.Rest, tick);
            return AntAct.Store;
        }

        if (a.Behaviour != Behaviour.Rest && s.Food.Id != 0 && trusts)
        {
            if (a.Target != 0 && a.BusyUntil == 0 && tick - a.TargetTick > 20 * Second)
            {
                a.IgnoresUntil = tick + 60 * Second;                      // it can smell it but not get there
                a.Target = 0;
                return AntAct.None;
            }
            Motor.GoTo(ref a, s.Food.X, s.Food.Y);
            if (a.Target == 0) return AntAct.Claim;
            if (s.Food.Distance > 1.2f) return AntAct.None;
            Motor.Rest(ref a);
            return AntAct.Cut;
        }

        switch (a.Behaviour)
        {
            case Behaviour.Rest:
                bool settled = s.Underground && a.HomeMark > 100 * (0.5f + 0.45f * a.Eagerness);
                if (!settled)
                {
                    GoHome(ref a, s, 0.7f);
                    // no nest to be found: better off looking for food
                    if (tick - a.BehaviourTick > 180 * Second) Start(ref a, Behaviour.Forage, tick);
                    return AntAct.None;
                }
                Motor.Rest(ref a);
                // a little by itself, much more when a loaded nestmate has just come in
                float urge = 0.002f + 0.05f * s.Scents[(int)FieldId.Recruitment].Level;
                if (a.Rng.NextFloat() < urge * a.Eagerness * a.Eagerness) Start(ref a, Behaviour.Forage, tick);
                return AntAct.None;

            case Behaviour.FollowTrail:
                if (trail.Level < 0.05f) { Start(ref a, Behaviour.Forage, tick); break; }
                Motor.Follow(ref a, trail, 0.85f);
                // the end of the trail and nothing there: after a few seconds it stops believing in it
                if (trail.Slope <= 0 && a.Rng.NextFloat() < 0.06f)
                {
                    // in the nest it has only lost the way, outside the food is gone
                    a.IgnoresUntil = tick + (s.Underground ? 8 : 90) * Second;
                    Start(ref a, Behaviour.Forage, tick);
                }
                return AntAct.None;
        }

        // foraging (or exploring, which a worker does not do by itself)
        if (trusts && trail.Level > 0.05f + 0.4f * (1 - a.Eagerness)) { Start(ref a, Behaviour.FollowTrail, tick); return AntAct.None; }
        if (tick - a.BehaviourTick > (120 + 240 * a.Eagerness) * Second) Start(ref a, Behaviour.Rest, tick);
        Motor.Follow(ref a, home, s.Underground ? 0.5f : 0.12f, away: true);
        return AntAct.None;
    }

    /// <summary>Walks about around the nest and rests in turns.</summary>
    static AntAct Soldier(ref Ant a, in Senses s, long tick)
    {
        bool resting = a.Behaviour == Behaviour.Rest;
        if (a.Rng.NextFloat() < (resting ? 1 / 100f : 1 / 400f)) Start(ref a, resting ? Behaviour.Explore : Behaviour.Rest, tick);
        if (a.Behaviour != Behaviour.Rest) Motor.Explore(ref a);
        else if (s.Underground) Motor.Rest(ref a);
        else GoHome(ref a, s, 0.7f);
        return AntAct.None;
    }

    /// <summary>Stays where she is, but for a few steps now and then, never far from her own scent.</summary>
    static AntAct Queen(ref Ant a, in Senses s, long tick)
    {
        bool resting = a.Behaviour == Behaviour.Rest;
        if (a.Rng.NextFloat() < (resting ? 1 / 1500f : 1 / 5f)) Start(ref a, resting ? Behaviour.Explore : Behaviour.Rest, tick);
        if (a.Behaviour == Behaviour.Rest) Motor.Rest(ref a);
        else Motor.Follow(ref a, s.Scents[(int)FieldId.BroodQueen], 0.5f);
        return AntAct.None;
    }

    /// <summary>By the queen's scent as soon as there is any, which only ever leads to her; by the home marks before that.</summary>
    static void GoHome(ref Ant a, in Senses s, float keenness)
    {
        ref readonly var queen = ref s.Scents[(int)FieldId.BroodQueen];
        Motor.Follow(ref a, queen.Slope > 0 ? queen : s.Scents[(int)FieldId.Home], keenness);
    }

    static void Start(ref Ant a, Behaviour b, long tick)
    {
        if (a.Behaviour == b) return;
        a.Behaviour = b; a.BehaviourTick = tick;
    }
}
