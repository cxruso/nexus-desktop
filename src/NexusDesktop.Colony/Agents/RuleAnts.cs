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
    /// <summary>The chance per decision that the most eager ant sets out: to scout, and at the strongest call for help.</summary>
    const float ScoutsOut = 0.0003f, Recruits = 0.008f;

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
            GoHome(ref a, s, 0.85f, tick);
            // to a pile of the same, or sooner or later it starts one
            if (!s.AtHome || (!s.PileNear && a.Rng.NextFloat() > 0.01f)) return AntAct.None;
            // unloaded and straight back out, if it knows that there is more
            a.Scouts = false;
            Start(ref a, a.FoodMark > 0 ? Behaviour.FollowTrail : Behaviour.Rest, tick);
            return AntAct.Store;
        }

        if (a.Behaviour != Behaviour.Rest && s.Food.Id != 0 && trusts)
        {
            if (a.Target != 0 && a.BusyUntil == 0 && tick - a.TargetTick > 20 * Second)
            {
                a.IgnoresUntil = tick + 90 * Second;                      // it can smell it but not get there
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
                    GoHome(ref a, s, 0.7f, tick);
                    // no nest to be found: better off looking for food
                    if (home.Level < 0.005f && tick - a.BehaviourTick > 180 * Second) Start(ref a, Behaviour.Forage, tick);
                    return AntAct.None;
                }
                Settle(ref a, tick);
                // seldom by itself, and then as a scout; or because a loaded nestmate has just come in, to follow its trail
                float eager = 0.1f + 0.9f * a.Eagerness * a.Eagerness, luck = a.Rng.NextFloat() / eager;
                float recruited = Recruits * s.Scents[(int)FieldId.Recruitment].Level;
                if (luck < ScoutsOut + recruited) { Start(ref a, Behaviour.Forage, tick); a.Scouts = luck < ScoutsOut; }
                return AntAct.None;

            case Behaviour.FollowTrail:
                if (trail.Level < 0.05f) { Start(ref a, Behaviour.Forage, tick); break; }
                Motor.Follow(ref a, trail, 0.85f);
                // the end of the trail and nothing there: after a few seconds without getting closer it stops believing in it
                if (!Progresses(ref a, trail, tick) && tick - a.BestTick > 6 * Second)
                {
                    // in the nest it has only lost the way, outside the food is gone
                    a.IgnoresUntil = tick + (s.Underground ? 8 : 90) * Second;
                    Start(ref a, Behaviour.Forage, tick);
                }
                return AntAct.None;
        }

        // foraging (or exploring, which a worker does not do by itself)
        if (trusts && !a.Scouts && trail.Level > 0.05f + 0.4f * (1 - a.Eagerness)) { Start(ref a, Behaviour.FollowTrail, tick); return AntAct.None; }
        // where a trail led to nothing it looks about for a bit and then goes home, rather than add to a crowd out there
        bool searched = !trusts && !s.Underground && a.IgnoresUntil - tick < (90 - 20) * Second;
        if (searched || tick - a.BehaviourTick > (120 + 240 * a.Eagerness) * Second) { Start(ref a, Behaviour.Rest, tick); return AntAct.None; }
        // out by the fresh air, on away from the nest, and after a while wherever it leads
        if (s.Underground) Motor.Follow(ref a, s.Air, 0.6f);
        else if (trusts && tick - a.BehaviourTick < 60 * Second) Motor.Follow(ref a, home, 0.12f, away: true);
        else Motor.Explore(ref a, 0.6f);
        return AntAct.None;
    }

    /// <summary>Walks about around the nest and rests in turns.</summary>
    static AntAct Soldier(ref Ant a, in Senses s, long tick)
    {
        bool resting = a.Behaviour == Behaviour.Rest;
        if (a.Rng.NextFloat() < (resting ? 1 / 100f : 1 / 400f)) Start(ref a, resting ? Behaviour.Explore : Behaviour.Rest, tick);
        if (a.Behaviour != Behaviour.Rest) Motor.Explore(ref a);
        else if (s.Underground) Settle(ref a, tick);
        else GoHome(ref a, s, 0.7f, tick);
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

    /// <summary>
    /// By the queen's scent as soon as there is any, which only ever leads to her; by the home marks before that. Those
    /// have bumps: an ant that gets no closer for a while goes by its sense of direction for a bit.
    /// </summary>
    static void GoHome(ref Ant a, in Senses s, float keenness, long tick)
    {
        ref readonly var queen = ref s.Scents[(int)FieldId.BroodQueen];
        ref readonly var marks = ref s.Scents[(int)FieldId.Home];
        if (queen.Slope > 0) { Motor.Follow(ref a, queen, keenness); a.BestTick = tick; return; }
        if (tick < a.DetourUntil) { Motor.Head(ref a, MathF.Atan2(a.HomeY - a.Y, a.HomeX - a.X), 0.6f); return; }
        Motor.Follow(ref a, marks, keenness);
        if (Progresses(ref a, marks, tick) || tick - a.BestTick <= 5 * Second) return;
        a.DetourUntil = tick + (long)(a.Rng.Range(6, 14) * Second);
        a.Best = 0; a.BestTick = a.DetourUntil;
    }

    /// <summary>Whether the scent it follows is stronger here than anywhere on its way so far.</summary>
    static bool Progresses(ref Ant a, in Scent scent, long tick)
    {
        // back from 0..1 to how strong it is: near the source the level hardly changes any more
        float strength = scent.Level / MathF.Max(1e-6f, 1 - scent.Level);
        if (strength <= a.Best * 1.02f) return false;
        a.Best = strength; a.BestTick = tick;
        return true;
    }

    /// <summary>Rests, but not like a stone: now and then it walks a few steps.</summary>
    static void Settle(ref Ant a, long tick)
    {
        if (tick >= a.StirsUntil && a.Rng.NextFloat() < 0.008f) a.StirsUntil = tick + (long)(a.Rng.Range(1.5f, 6) * Second);
        if (tick < a.StirsUntil) { Motor.Explore(ref a); a.WantSpeed *= 0.6f; } else Motor.Rest(ref a);
    }

    static void Start(ref Ant a, Behaviour b, long tick)
    {
        if (a.Behaviour == b) return;
        a.Behaviour = b; a.BehaviourTick = tick;
        a.Best = 0; a.BestTick = tick;
    }
}
